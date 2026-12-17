// Ghost mode for the Sidelane Windows helper (see SidelaneWin.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

/// <summary>
/// Ghost mode: keep a window that is minimized or covered RENDERING (Chromium-based apps throttle
/// hidden windows: no frames, slow timers, delayed or lost taps) while it stays invisible and
/// click-through for the user, without ever activating it:
///   WS_EX_LAYERED|WS_EX_TRANSPARENT, alpha 1/255, HWND_TOPMOST (SWP_NOACTIVATE), SW_SHOWNOACTIVATE.
/// Measured in native/win/lab/GhostLab.cs (minimized: 0 fps; ghosted: 60 fps, visible, taps work).
/// Safety nets:
///  - the user activating the window (taskbar, Alt+Tab, the preview's "show" button) un-ghosts it at once;
///  - state is persisted per helper process (ghost-state-PID.json) BEFORE anything is touched, so a
///    successor restores the leftovers of a helper that died - but never those of a helper still alive;
///  - a window that already looks ghosted (another helper / tool hides it) is refused, so its hidden
///    look can never be saved as its "previous state";
///  - stdin EOF (the server went away) restores everything.
/// </summary>
static class Ghosts
{
    const int GWL_EXSTYLE = -20;
    const long WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    const int SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7, SW_RESTORE = 9;
    const uint LWA_ALPHA = 0x2;
    const int GhostThresholdPercent = 90;

    public class State
    {
        public long Hwnd; public long ExStyle; public bool Layered; public uint Key; public byte Alpha; public uint LFlags;
        public bool WasMinimized; public bool WasTopmost; public long InsertAfter; public long Owner; public string Title;
    }

    static readonly object Lock = new object();
    static readonly Dictionary<long, State> Active = new Dictionary<long, State>();
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string stateDir, statePath;
    static Timer watcher;
    /// <summary>Windows the user brought up while ghosted (reported once to the agent).</summary>
    static readonly HashSet<long> TakenOver = new HashSet<long>();

    static uint Me { get { return (uint)Process.GetCurrentProcess().Id; } }

    public static void Init(string path)
    {
        string legacy = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sidelane", "ghost-state.json");
        stateDir = Path.GetDirectoryName(legacy);
        statePath = Path.Combine(stateDir, "ghost-state-" + Me + ".json");
        try
        {
            if (Directory.Exists(stateDir))
                foreach (var file in Directory.GetFiles(stateDir, "ghost-state*.json"))
                {
                    if (string.Equals(file, statePath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (OwnerAlive(file)) continue; // a live helper owns these windows: never touch them
                    foreach (var s in Load(file)) if (Win.IsWindow(new IntPtr(s.Hwnd))) Restore(s, true);
                    File.Delete(file);
                }
        }
        catch { /* best effort */ }
        watcher = new Timer(_ => Watch(), null, 150, 150);
    }

    static List<State> Load(string file)
    {
        try { return Json.Deserialize<List<State>>(File.ReadAllText(file)) ?? new List<State>(); }
        catch { return new List<State>(); }
    }

    /// <summary>ghost-state-PID.json: alive if that PID is a running Sidelane helper. Legacy ghost-state.json: alive if any other helper runs.</summary>
    static bool OwnerAlive(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        uint pid;
        if (name.StartsWith("ghost-state-") && uint.TryParse(name.Substring(12), out pid)) return IsHelper(pid);
        foreach (var p in Process.GetProcesses())
            if (p.Id != Me && p.ProcessName.StartsWith("SidelaneWin", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool IsHelper(uint pid)
    {
        if (pid == Me || !Win.ProcessAlive(pid)) return false;
        try { return Process.GetProcessById((int)pid).ProcessName.StartsWith("SidelaneWin", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static void Persist()
    {
        try
        {
            Directory.CreateDirectory(stateDir);
            if (Active.Count == 0) { if (File.Exists(statePath)) File.Delete(statePath); }
            else
            {
                string tmp = statePath + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(new List<State>(Active.Values)));
                if (File.Exists(statePath)) File.Delete(statePath);
                File.Move(tmp, statePath);
            }
        }
        catch { }
    }

    /// <summary>The user brought a ghosted window to the front: make it visible again immediately.</summary>
    static void Watch()
    {
        var closed = new List<long>();
        lock (Lock)
        {
            if (Active.Count == 0) return;
            IntPtr fg = Win.GetAncestor(Win.GetForegroundWindow(), 2);
            var gone = new List<long>();
            foreach (var s in Active.Values)
            {
                var h = new IntPtr(s.Hwnd);
                if (!Win.IsWindow(h)) { gone.Add(s.Hwnd); continue; }
                if (fg == h) { Restore(s, false); gone.Add(s.Hwnd); TakenOver.Add(s.Hwnd); EventLog.Write("ghost OFF (user took it back) hwnd=" + s.Hwnd); }
            }
            if (gone.Count > 0) { foreach (var g in gone) Active.Remove(g); Persist(); closed.AddRange(gone); }
        }
        foreach (var g in closed) Previews.Close(g);
    }

    static bool LooksGhosted(IntPtr h, long exStyle)
    {
        if ((exStyle & WS_EX_LAYERED) == 0 || (exStyle & WS_EX_TRANSPARENT) == 0) return false;
        uint key, flags; byte alpha;
        return Win.GetLayeredWindowAttributes(h, out key, out alpha, out flags) && (flags & LWA_ALPHA) != 0 && alpha <= 2;
    }

    /// <summary>
    /// The window is already invisible + click-through. If a dead helper left it so, restore it from that
    /// helper's record first; if a live helper (another agent session) holds it, refuse.
    /// </summary>
    static void ResolveForeignGhost(IntPtr h)
    {
        long key = h.ToInt64();
        if (Directory.Exists(stateDir))
            foreach (var file in Directory.GetFiles(stateDir, "ghost-state*.json"))
            {
                if (string.Equals(file, statePath, StringComparison.OrdinalIgnoreCase)) continue;
                var list = Load(file);
                var mine = list.Find(s => s.Hwnd == key);
                if (mine == null) continue;
                if (OwnerAlive(file))
                    throw new Exception("IN_USE: this window is being kept working invisibly by another Sidelane session (another agent is using it).");
                Restore(mine, true);
                list.Remove(mine);
                try { if (list.Count == 0) File.Delete(file); else File.WriteAllText(file, Json.Serialize(list)); } catch { }
                return;
            }
        throw new Exception("UNSAFE: the window is currently transparent and click-through (another program hides it). " +
                            "Sidelane will not touch it, so its normal look cannot be lost. Ask the user.");
    }

    public static Dictionary<string, object> EnsureRenderable(IntPtr h, Dictionary<string, object> coverage)
    {
        bool showPreview = false;
        Dictionary<string, object> result;
        lock (Lock)
        {
            long key = h.ToInt64();
            bool takenOver = TakenOver.Remove(key);
            if (Active.ContainsKey(key)) return Result(true, false, 0, takenOver);
            bool minimized = Win.IsIconic(h);
            int covered = Convert.ToInt32(coverage["coveredPercent"]);
            // Chromium only stops rendering a window that is (almost) fully occluded. A partly visible
            // window keeps working - and must stay visible for the user, so leave it alone.
            if (!minimized && covered < GhostThresholdPercent) return Result(false, false, covered, takenOver);
            long ex = Win.GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if (LooksGhosted(h, ex)) { ResolveForeignGhost(h); ex = Win.GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64(); minimized = Win.IsIconic(h); }
            var s = new State { Hwnd = key, ExStyle = ex, WasMinimized = minimized, Owner = Me, Title = Win.Text(h) };
            s.Layered = (s.ExStyle & WS_EX_LAYERED) != 0;
            s.WasTopmost = (s.ExStyle & WS_EX_TOPMOST) != 0;
            if (s.Layered) Win.GetLayeredWindowAttributes(h, out s.Key, out s.Alpha, out s.LFlags);
            s.InsertAfter = Win.GetWindow(h, 3 /* GW_HWNDPREV */).ToInt64();
            Active[key] = s;
            Persist(); // before touching anything, so a crash can always be undone
            // 1) invisible + click-through FIRST: nothing ever flashes, the mouse passes through
            Win.SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(s.ExStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT));
            Win.SetLayeredWindowAttributes(h, 0, 1, LWA_ALPHA);
            // 2) un-minimize without activation
            if (minimized) Win.ShowWindow(h, SW_SHOWNOACTIVATE);
            // 3) above everything so nothing occludes it, without activation
            Win.SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            result = Result(true, minimized, covered, takenOver);
            EventLog.Write("ghost ON hwnd=" + key + " '" + s.Title + "' wasMinimized=" + minimized + " covered=" + covered + "%");
            showPreview = true;
        }
        if (showPreview) Previews.Open(h, Win.Text(h));
        return result;
    }

    static Dictionary<string, object> Result(bool ghosted, bool wasMinimized, int covered, bool takenOver)
    {
        return new Dictionary<string, object> {
            { "ghosted", ghosted }, { "wasMinimized", wasMinimized }, { "coveredPercent", covered }, { "userActivatedMeanwhile", takenOver } };
    }

    /// <summary>Exact reverse of ghosting. reminimize=false when the user brought it up (they want to see it).</summary>
    static void Restore(State s, bool reminimize)
    {
        var h = new IntPtr(s.Hwnd);
        if (!s.WasTopmost) Win.SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (reminimize)
        {
            var after = new IntPtr(s.InsertAfter);
            if (!s.WasMinimized && after != IntPtr.Zero && Win.IsWindow(after))
                Win.SetWindowPos(h, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); // back under what covered it
            if (s.WasMinimized) Win.ShowWindow(h, SW_SHOWMINNOACTIVE); // still invisible while it animates
        }
        if (s.Layered) Win.SetLayeredWindowAttributes(h, s.Key, s.Alpha, s.LFlags);
        Win.SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(s.ExStyle));
        Win.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static bool Release(IntPtr h, bool reminimize)
    {
        lock (Lock)
        {
            State s;
            if (!Active.TryGetValue(h.ToInt64(), out s)) return false;
            if (Win.IsWindow(h)) Restore(s, reminimize);
            Active.Remove(h.ToInt64());
            EventLog.Write("ghost OFF (released) hwnd=" + s.Hwnd);
            Persist();
        }
        Previews.Close(h.ToInt64());
        return true;
    }

    /// <summary>The user pressed "show" in the preview: give the window back, visible, and bring it up for them.</summary>
    public static void UserTakeover(long hwnd)
    {
        EventLog.Write("ghost OFF (user pressed Show in the preview) hwnd=" + hwnd);
        var h = new IntPtr(hwnd);
        lock (Lock)
        {
            State s;
            if (Active.TryGetValue(hwnd, out s))
            {
                if (Win.IsWindow(h)) Restore(s, false);
                Active.Remove(hwnd);
                TakenOver.Add(hwnd);
                Persist();
            }
        }
        Previews.Close(hwnd);
        if (Win.IsWindow(h))
        {
            if (Win.IsIconic(h)) Win.ShowWindow(h, SW_RESTORE);
            Win.SetForegroundWindow(h); // allowed: the user just clicked our preview
        }
    }

    public static int ReleaseAll()
    {
        List<long> all;
        int n = 0;
        lock (Lock)
        {
            all = new List<long>(Active.Keys);
            foreach (var s in new List<State>(Active.Values)) { if (Win.IsWindow(new IntPtr(s.Hwnd))) Restore(s, true); n++; }
            Active.Clear();
            Persist();
        }
        foreach (var h in all) Previews.Close(h);
        return n;
    }

    public static bool IsGhosted(IntPtr h) { lock (Lock) return Active.ContainsKey(h.ToInt64()); }
}
