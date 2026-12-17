// Sidelane native helper for Windows.
//
// Drives native windows (Chromium-based apps such as WeChat mini-programs, Electron apps, classic Win32)
// WITHOUT activating them, so the user's keyboard focus and mouse are never taken.
//
// Channel choice is evidence-based (native/win/lab/FocusLab.cs, run on an invisible desktop):
//   MSAA accDoDefaultAction / put_accValue  -> work and do NOT activate a Chromium window
//   UIA Invoke/SetValue/ScrollPattern/SetFocus, posted mouse clicks -> work but ACTIVATE it
// So actions use MSAA only. Reading (tree walk, PrintWindow screenshot) never activates.
//
// Protocol: one JSON object per line on stdin -> one JSON object per line on stdout.
//   {"id":1,"cmd":"windows","query":"粤就业"}
//   {"id":2,"cmd":"snapshot","hwnd":330566,"maxNodes":1500}
//   {"id":3,"cmd":"click","hwnd":330566,"ref":"0.3.1","expectRole":42,"expectName":"选择"}
//   {"id":4,"cmd":"setValue","hwnd":330566,"ref":"0.3.2","value":"AI 工程师","expectRole":42}
//   {"id":5,"cmd":"screenshot","hwnd":330566}
//   {"id":6,"cmd":"focusState"}
// Every action reply carries a "guard" describing whether the target got activated.
//
// Build (done automatically by the Node side): csc /codepage:65001 /r:Accessibility.dll
//   /r:System.Web.Extensions.dll /r:System.Drawing.dll SidelaneWin.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Accessibility;

static class Win
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr v);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    public static bool Cloaked(IntPtr h) { int v; return DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out v, 4) == 0 && v != 0; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    [DllImport("kernel32.dll")] public static extern uint GetTickCount();
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder s, ref int n);
    [DllImport("oleacc.dll")] public static extern int AccessibleObjectFromWindow(IntPtr h, uint objId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible acc);
    [DllImport("oleacc.dll")] public static extern int AccessibleChildren(IAccessible parent, int start, int count, [Out] object[] children, out int obtained);

    public static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static string Cls(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static uint LastInput() { var li = new LASTINPUTINFO(); li.cbSize = (uint)Marshal.SizeOf(li); GetLastInputInfo(ref li); return li.dwTime; }
    public static string Exe(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try { var s = new StringBuilder(1024); int n = 1024; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : ""; }
        finally { CloseHandle(h); }
    }
}

/// <summary>
/// Ghost mode: keep a window that is minimized or covered RENDERING (Chromium-based apps throttle
/// hidden windows: no frames, slow timers, delayed or lost taps) while it stays invisible and
/// click-through for the user, without ever activating it:
///   WS_EX_LAYERED|WS_EX_TRANSPARENT, alpha 1/255, HWND_TOPMOST (SWP_NOACTIVATE), SW_SHOWNOACTIVATE.
/// Measured in native/win/lab/GhostLab.cs (minimized: 0 fps; ghosted: 60 fps, visible, taps work).
/// Safety nets: the user activating the window (taskbar, Alt+Tab) un-ghosts it at once; state is
/// persisted so a crashed helper's successor restores leftovers; stdin EOF restores everything.
/// </summary>
static class Ghosts
{
    const int GWL_EXSTYLE = -20;
    const long WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    const int SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
    const uint LWA_ALPHA = 0x2;
    const int GhostThresholdPercent = 90;

    class State
    {
        public long Hwnd; public long ExStyle; public bool Layered; public uint Key; public byte Alpha; public uint LFlags;
        public bool WasMinimized; public bool WasTopmost; public long InsertAfter;
    }

    static readonly object Lock = new object();
    static readonly Dictionary<long, State> Active = new Dictionary<long, State>();
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string statePath;
    static Timer watcher;
    /// <summary>Windows the user activated while ghosted (reported once to the agent).</summary>
    static readonly HashSet<long> TakenOver = new HashSet<long>();

    public static void Init(string path)
    {
        statePath = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sidelane", "ghost-state.json");
        // Leftovers of a helper that died while a window was ghosted: restore them now.
        try
        {
            if (File.Exists(statePath))
            {
                var left = Json.Deserialize<List<State>>(File.ReadAllText(statePath)) ?? new List<State>();
                foreach (var s in left) if (Win.IsWindow(new IntPtr(s.Hwnd))) Restore(s, true);
                File.Delete(statePath);
            }
        }
        catch { /* best effort */ }
        watcher = new Timer(_ => Watch(), null, 150, 150);
    }

    static void Persist()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(statePath));
            if (Active.Count == 0) { if (File.Exists(statePath)) File.Delete(statePath); }
            else File.WriteAllText(statePath, Json.Serialize(new List<State>(Active.Values)));
        }
        catch { }
    }

    /// <summary>The user brought a ghosted window to the front: make it visible again immediately.</summary>
    static void Watch()
    {
        lock (Lock)
        {
            if (Active.Count == 0) return;
            IntPtr fg = Win.GetAncestor(Win.GetForegroundWindow(), 2);
            var gone = new List<long>();
            foreach (var s in Active.Values)
            {
                var h = new IntPtr(s.Hwnd);
                if (!Win.IsWindow(h)) { gone.Add(s.Hwnd); continue; }
                if (fg == h) { Restore(s, false); gone.Add(s.Hwnd); TakenOver.Add(s.Hwnd); }
            }
            if (gone.Count > 0) { foreach (var g in gone) Active.Remove(g); Persist(); }
        }
    }

    public static object EnsureRenderable(IntPtr h, Dictionary<string, object> coverage)
    {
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
            var s = new State { Hwnd = key, ExStyle = Win.GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64(), WasMinimized = minimized };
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
            return Result(true, minimized, covered, takenOver);
        }
    }

    static Dictionary<string, object> Result(bool ghosted, bool wasMinimized, int covered, bool takenOver)
    {
        return new Dictionary<string, object> {
            { "ghosted", ghosted }, { "wasMinimized", wasMinimized }, { "coveredPercent", covered }, { "userActivatedMeanwhile", takenOver } };
    }

    /// <summary>Exact reverse of ghosting. reminimize=false when the user activated it (they want to see it).</summary>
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

    public static object Release(IntPtr h, bool reminimize)
    {
        lock (Lock)
        {
            State s;
            if (!Active.TryGetValue(h.ToInt64(), out s)) return false;
            if (Win.IsWindow(h)) Restore(s, reminimize);
            Active.Remove(h.ToInt64());
            Persist();
            return true;
        }
    }

    public static object ReleaseAll()
    {
        lock (Lock)
        {
            int n = 0;
            foreach (var s in new List<State>(Active.Values)) { if (Win.IsWindow(new IntPtr(s.Hwnd))) Restore(s, true); n++; }
            Active.Clear();
            Persist();
            return n;
        }
    }

    public static bool IsGhosted(IntPtr h) { lock (Lock) return Active.ContainsKey(h.ToInt64()); }
}

class Node
{
    public IAccessible Acc;
    public object Child; // CHILDID_SELF (0) or a simple child id
}

static class Program
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
    const uint OBJID_CLIENT = 0xFFFFFFFC;

    [STAThread]
    static int Main(string[] args)
    {
        Win.SetProcessDPIAware();
        Ghosts.Init(args.Length > 0 ? args[0] : null);
        Console.InputEncoding = new UTF8Encoding(false);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        stdout.WriteLine(Json.Serialize(new Dictionary<string, object> { { "ready", true }, { "pid", Process.GetCurrentProcess().Id } }));
        string line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            object id = null;
            Dictionary<string, object> reply;
            try
            {
                var req = Json.Deserialize<Dictionary<string, object>>(line);
                id = req.ContainsKey("id") ? req["id"] : null;
                reply = new Dictionary<string, object> { { "id", id }, { "ok", true }, { "result", Handle(req) } };
            }
            catch (Exception e)
            {
                reply = new Dictionary<string, object> { { "id", id }, { "ok", false }, { "error", e.Message } };
            }
            stdout.WriteLine(Json.Serialize(reply));
        }
        Ghosts.ReleaseAll(); // stdin closed: the server went away, never leave a window invisible
        return 0;
    }

    static object Handle(Dictionary<string, object> r)
    {
        string cmd = (string)r["cmd"];
        switch (cmd)
        {
            case "windows": return Windows(r.ContainsKey("query") ? (string)r["query"] : null);
            case "focusState": return FocusState();
            case "snapshot": return Snapshot(H(r), r.ContainsKey("maxNodes") ? Convert.ToInt32(r["maxNodes"]) : 1500);
            case "click": return Guarded(H(r), () => { var n = Resolve(H(r), r); n.Acc.accDoDefaultAction(n.Child); });
            case "setValue": return Guarded(H(r), () => { var n = Resolve(H(r), r); n.Acc.set_accValue(n.Child, (string)r["value"]); });
            case "readValue": { var n = Resolve(H(r), r); return Safe(() => n.Acc.get_accValue(n.Child)); }
            case "screenshot": return Screenshot(H(r));
            case "coverage": return Coverage(H(r));
            case "ensureRenderable": return Ghosts.EnsureRenderable(H(r), (Dictionary<string, object>)Coverage(H(r)));
            case "release": return Ghosts.Release(new IntPtr(Convert.ToInt64(r["hwnd"])), true);
            case "releaseAll": return Ghosts.ReleaseAll();
            case "restoreForeground": return RestoreForeground(new IntPtr(Convert.ToInt64(r["to"])));
            default: throw new Exception("unknown cmd " + cmd);
        }
    }

    static IntPtr H(Dictionary<string, object> r)
    {
        var h = new IntPtr(Convert.ToInt64(r["hwnd"]));
        if (!Win.IsWindow(h)) throw new Exception("window " + h + " no longer exists");
        return h;
    }

    static string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }

    // ---------------------------------------------------------------- windows

    static object Windows(string query)
    {
        var list = new List<object>();
        Win.EnumWindows((h, l) =>
        {
            if (!Win.IsWindowVisible(h)) return true;
            string t = Win.Text(h);
            if (t.Length == 0) return true;
            if (query != null && t.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) return true;
            uint pid; Win.GetWindowThreadProcessId(h, out pid);
            Win.RECT rc; Win.GetWindowRect(h, out rc);
            list.Add(new Dictionary<string, object> {
                { "hwnd", h.ToInt64() }, { "title", t }, { "className", Win.Cls(h) }, { "pid", pid },
                { "exe", Path.GetFileName(Win.Exe(pid)) }, { "minimized", Win.IsIconic(h) },
                { "rect", new[] { rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top } },
            });
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static object FocusState()
    {
        IntPtr fg = Win.GetForegroundWindow();
        return new Dictionary<string, object> {
            { "foreground", fg.ToInt64() }, { "foregroundRoot", Win.GetAncestor(fg, 2).ToInt64() },
            { "idleMs", unchecked(Win.GetTickCount() - Win.LastInput()) },
        };
    }

    // ---------------------------------------------------------------- MSAA tree

    static IAccessible Root(IntPtr h)
    {
        Guid iid = IID_IAccessible;
        IAccessible acc;
        int hr = Win.AccessibleObjectFromWindow(h, OBJID_CLIENT, ref iid, out acc);
        if (hr != 0 || acc == null) throw new Exception("window does not expose accessibility (MSAA), hr=0x" + hr.ToString("X"));
        return acc;
    }

    static List<Node> Children(IAccessible acc)
    {
        var result = new List<Node>();
        int n = 0;
        try { n = acc.accChildCount; } catch { }
        if (n <= 0) return result;
        var kids = new object[n];
        int got;
        if (Win.AccessibleChildren(acc, 0, n, kids, out got) != 0) return result;
        for (int i = 0; i < got; i++)
        {
            var a = kids[i] as IAccessible;
            result.Add(a != null ? new Node { Acc = a, Child = 0 } : new Node { Acc = acc, Child = kids[i] });
        }
        return result;
    }

    static int RoleOf(Node n) { try { return Convert.ToInt32(n.Acc.get_accRole(n.Child)); } catch { return 0; } }
    static int StateOf(Node n) { try { return Convert.ToInt32(n.Acc.get_accState(n.Child)); } catch { return 0; } }

    static object Snapshot(IntPtr h, int maxNodes)
    {
        var nodes = new List<object>();
        var root = new Node { Acc = Root(h), Child = 0 };
        bool truncated = false;
        Walk(root, "", 0, nodes, maxNodes, ref truncated);
        Win.RECT rc; Win.GetWindowRect(h, out rc);
        return new Dictionary<string, object> {
            { "title", Win.Text(h) }, { "nodes", nodes }, { "truncated", truncated },
            { "windowRect", new[] { rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top } },
        };
    }

    static void Walk(Node n, string path, int depth, List<object> outNodes, int max, ref bool truncated)
    {
        if (outNodes.Count >= max) { truncated = true; return; }
        int x = 0, y = 0, w = 0, hgt = 0;
        try { n.Acc.accLocation(out x, out y, out w, out hgt, n.Child); } catch { }
        outNodes.Add(new Dictionary<string, object> {
            { "ref", path }, { "depth", depth }, { "role", RoleOf(n) }, { "state", StateOf(n) },
            { "name", Safe(() => n.Acc.get_accName(n.Child)) }, { "value", Safe(() => n.Acc.get_accValue(n.Child)) },
            { "defaultAction", Safe(() => n.Acc.get_accDefaultAction(n.Child)) },
            { "rect", new[] { x, y, w, hgt } },
        });
        if (!(n.Child is int) || (int)n.Child != 0) return; // simple children have no children
        if (depth > 80) return;
        var kids = Children(n.Acc);
        for (int i = 0; i < kids.Count; i++)
            Walk(kids[i], path.Length == 0 ? i.ToString() : path + "." + i, depth + 1, outNodes, max, ref truncated);
    }

    /// <summary>Re-walk a ref path and verify the node still is what the snapshot said.</summary>
    static Node Resolve(IntPtr h, Dictionary<string, object> r)
    {
        string path = (string)r["ref"];
        var node = new Node { Acc = Root(h), Child = 0 };
        if (path.Length > 0)
        {
            foreach (string part in path.Split('.'))
            {
                var kids = Children(node.Acc);
                int i = int.Parse(part);
                if (i >= kids.Count) throw new Exception("STALE: the element is gone (the window changed). Take a new snapshot.");
                node = kids[i];
            }
        }
        if (r.ContainsKey("expectRole") && r["expectRole"] != null && Convert.ToInt32(r["expectRole"]) != RoleOf(node))
            throw new Exception("STALE: the element at this ref changed (role). Take a new snapshot.");
        if (r.ContainsKey("expectName") && r["expectName"] != null && (string)r["expectName"] != Safe(() => node.Acc.get_accName(node.Child)))
            throw new Exception("STALE: the element at this ref changed (name). Take a new snapshot.");
        return node;
    }

    // ---------------------------------------------------------------- guard

    /// <summary>
    /// Run an action and report whether the target window got activated by it. A foreground change is
    /// attributed to the action only if the user did not touch keyboard/mouse meanwhile.
    /// </summary>
    static object Guarded(IntPtr target, Action act)
    {
        IntPtr fg0 = Win.GetForegroundWindow();
        uint input0 = Win.LastInput();
        act();
        Thread.Sleep(150);
        IntPtr fg1 = Win.GetForegroundWindow();
        bool userInput = Win.LastInput() != input0;
        IntPtr root1 = Win.GetAncestor(fg1, 2);
        bool activated = fg1 != fg0 && !userInput && (fg1 == target || root1 == target);
        bool restored = false;
        if (activated && fg0 != IntPtr.Zero) restored = (bool)RestoreForeground(fg0);
        return new Dictionary<string, object> {
            { "guard", new Dictionary<string, object> {
                { "foregroundBefore", fg0.ToInt64() }, { "foregroundAfter", fg1.ToInt64() },
                { "userInputDuring", userInput }, { "targetActivated", activated }, { "restored", restored } } },
        };
    }

    static object RestoreForeground(IntPtr to)
    {
        if (!Win.IsWindow(to)) return false;
        IntPtr fg = Win.GetForegroundWindow();
        uint dummy;
        uint fgThread = Win.GetWindowThreadProcessId(fg, out dummy);
        uint me = Win.GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && Win.AttachThreadInput(me, fgThread, true);
        try { Win.SetForegroundWindow(to); }
        finally { if (attached) Win.AttachThreadInput(me, fgThread, false); }
        return Win.GetForegroundWindow() == to;
    }

    // ---------------------------------------------------------------- visibility

    /// <summary>
    /// How much of the window is covered by visible windows above it in z-order (sampled on a 20 px grid).
    /// Chromium-based apps stop rendering and throttle covered windows: background actions then lag or are lost.
    /// </summary>
    static object Coverage(IntPtr h)
    {
        Win.RECT t; Win.GetWindowRect(h, out t);
        if (Win.IsIconic(h)) return new Dictionary<string, object> { { "minimized", true }, { "coveredPercent", 100 }, { "coveredBy", new string[0] } };
        const int cell = 20;
        int cols = Math.Max(1, (t.Right - t.Left) / cell), rows = Math.Max(1, (t.Bottom - t.Top) / cell);
        var covered = new bool[cols, rows];
        int total = cols * rows, count = 0;
        var by = new List<string>();
        for (IntPtr w = Win.GetWindow(h, 3 /* GW_HWNDPREV */); w != IntPtr.Zero; w = Win.GetWindow(w, 3))
        {
            if (!Win.IsWindowVisible(w) || Win.IsIconic(w) || Win.Cloaked(w)) continue;
            Win.RECT r; Win.GetWindowRect(w, out r);
            int added = 0;
            for (int i = 0; i < cols; i++)
                for (int j = 0; j < rows; j++)
                {
                    int x = t.Left + i * cell + cell / 2, y = t.Top + j * cell + cell / 2;
                    if (!covered[i, j] && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) { covered[i, j] = true; added++; }
                }
            if (added > 0) { count += added; by.Add(Win.Text(w)); }
        }
        return new Dictionary<string, object> { { "minimized", false }, { "coveredPercent", count * 100 / total }, { "coveredBy", by } };
    }

    // ---------------------------------------------------------------- screenshot

    static object Screenshot(IntPtr h)
    {
        if (Win.IsIconic(h)) throw new Exception("the window is minimized; Windows does not render minimized windows");
        Win.RECT rc; Win.GetWindowRect(h, out rc);
        int w = rc.Right - rc.Left, hgt = rc.Bottom - rc.Top;
        if (w <= 0 || hgt <= 0) throw new Exception("window has no size");
        using (var bmp = new Bitmap(w, hgt, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                // PW_RENDERFULLCONTENT (2): captures DirectComposition/GPU content even when covered. Never activates.
                bool ok = Win.PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
                if (!ok) throw new Exception("PrintWindow failed");
            }
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return new Dictionary<string, object> { { "png", Convert.ToBase64String(ms.ToArray()) }, { "width", w }, { "height", hgt } };
            }
        }
    }
}
