// Sidelane native helper for Windows.
//
// Drives native windows (Chromium-based apps such as WeChat mini-programs, Electron apps, classic Win32)
// WITHOUT activating them, so the user's keyboard focus and mouse are never taken.
//
// Channel choice is evidence-based (native/win/lab/FocusLab.cs, run on an invisible desktop):
//   MSAA accDoDefaultAction / put_accValue  -> work and do NOT activate a Chromium window
//   UIA Invoke/SetValue/ScrollPattern/SetFocus, posted mouse clicks -> work but ACTIVATE it
// So actions use MSAA only. Reading (tree walk, PrintWindow screenshot) never activates. No input is
// ever injected (no SendInput, no posted keys, no clipboard), so the user's mouse, keyboard and
// clipboard are never touched.
//
// Protocol: one JSON object per line on stdin -> one JSON object per line on stdout ({id, ok, result|error}).
//   {"id":1,"cmd":"windows","query":"粤就业"}          {"id":2,"cmd":"snapshot","hwnd":330566,"maxNodes":1500}
//   {"id":3,"cmd":"click","hwnd":330566,"ref":"0.3.1","expectRole":42,"expectName":"选择"}
//   {"id":4,"cmd":"setValue","hwnd":330566,"ref":"0.3.2","value":"AI 工程师","expectRole":42}
//   {"id":5,"cmd":"screenshot","hwnd":330566}          {"id":6,"cmd":"focusState"}
//   {"id":7,"cmd":"activity","hwnds":[330566]}         {"id":8,"cmd":"configure","preview":true}
//   {"id":9,"cmd":"askConsent","app":"…","exePath":"…","title":"…","reason":"…","timeoutMs":120000}  (replies when answered)
// Every action reply carries a "guard" describing whether the target got activated.
// SidelaneWin.exe --spawn <program> [args...]: start a program detached (outside this job and process
// tree, so closing a terminal cannot kill it) and print {"pid":…}.
//
// Build (done automatically by the Node side): csc /codepage:65001 /r:Accessibility.dll
//   /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll *.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Accessibility;

class Node
{
    public IAccessible Acc;
    public object Child; // CHILDID_SELF (0) or a simple child id
}

/// <summary>stdout is shared by the request loop and the UI thread (consent answers arrive later).</summary>
static class Out
{
    public static readonly object NoReply = new object();
    static readonly object Lock = new object();
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static StreamWriter w;

    public static void Init() { w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }; }
    public static void Write(object o) { string s = Json.Serialize(o); lock (Lock) w.WriteLine(s); }
    public static void Reply(object id, object result) { Write(new Dictionary<string, object> { { "id", id }, { "ok", true }, { "result", result } }); }
    public static void Fail(object id, string error) { Write(new Dictionary<string, object> { { "id", id }, { "ok", false }, { "error", error } }); }
}

static class Program
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
    const uint OBJID_CLIENT = 0xFFFFFFFC;
    static readonly uint Me = (uint)Process.GetCurrentProcess().Id;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--spawn") return Spawn(args);
        Win.SetProcessDPIAware();
        bool promptOnly = args.Length == 1 && args[0] == "--prompt-only";
        if (!promptOnly)
        {
            Ghosts.Init(args.Length > 0 ? args[0] : null);
            EventLog.Init(Path.GetDirectoryName(args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sidelane", "x")));
        }
        Ui.Start(!promptOnly);
        Out.Init();
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        Out.Write(new Dictionary<string, object> { { "ready", true }, { "pid", (int)Me }, { "activity", Activity.Available } });
        string line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            object id = null;
            try
            {
                var req = Json.Deserialize<Dictionary<string, object>>(line);
                id = req.ContainsKey("id") ? req["id"] : null;
                if (promptOnly)
                {
                    if (Str(req, "cmd") != "askRemoteConsent" || Str(req, "destination").Length == 0)
                        throw new Exception("Expected a remote consent prompt");
                    ConsentPrompt.Ask(id, Str(req, "app"), Str(req, "exePath"), Str(req, "title"), Str(req, "reason"),
                        Convert.ToInt32(req["timeoutMs"]), Str(req, "destination"));
                    continue;
                }
                var result = Handle(req, id);
                if (result != Out.NoReply) Out.Reply(id, result);
            }
            catch (Exception e) { Out.Fail(id, e.Message); }
        }
        if (!promptOnly) Ghosts.ReleaseAll(); // stdin closed: the server went away, never leave a window invisible
        return 0;
    }

    static readonly HashSet<string> Logged = new HashSet<string> { "snapshot", "click", "setValue", "scroll", "screenshot", "ensureRenderable", "release", "releaseAll" };

    static object Handle(Dictionary<string, object> r, object id)
    {
        string cmd = (string)r["cmd"];
        if (Logged.Contains(cmd))
        {
            string what = r.ContainsKey("hwnd") ? EventLog.Window(new IntPtr(Convert.ToInt64(r["hwnd"]))) : "";
            if (cmd == "scroll" && r.ContainsKey("kind")) what += " kind=" + r["kind"];
            EventLog.Write("agent " + cmd + " " + what);
        }
        switch (cmd)
        {
            case "windows": return Windows(r.ContainsKey("query") ? (string)r["query"] : null);
            case "focusState": return FocusState();
            case "snapshot": return Snapshot(H(r), r.ContainsKey("maxNodes") ? Convert.ToInt32(r["maxNodes"]) : 1500);
            case "click": return Guarded(H(r), () => { var n = Resolve(H(r), r); n.Acc.accDoDefaultAction(n.Child); });
            case "setValue": return Guarded(H(r), () => { var n = Resolve(H(r), r); n.Acc.set_accValue(n.Child, (string)r["value"]); });
            case "readValue": { var n = Resolve(H(r), r); return Safe(() => n.Acc.get_accValue(n.Child)); }
            case "scroll": return Scroll(H(r), r);
            case "screenshot": return Screenshot(H(r));
            case "coverage": return Coverage(H(r));
            case "ensureRenderable": return Ghosts.EnsureRenderable(H(r), (Dictionary<string, object>)Coverage(H(r)));
            case "release": return Ghosts.Release(new IntPtr(Convert.ToInt64(r["hwnd"])), true);
            case "releaseAll": return Ghosts.ReleaseAll();
            case "restoreForeground": return RestoreForeground(new IntPtr(Convert.ToInt64(r["to"])));
            case "activity":
            {
                var list = new List<long>();
                if (r.ContainsKey("hwnds") && r["hwnds"] is System.Collections.IEnumerable)
                    foreach (var x in (System.Collections.IEnumerable)r["hwnds"]) list.Add(Convert.ToInt64(x));
                return Activity.Query(list);
            }
            case "configure":
                if (r.ContainsKey("preview")) Previews.Configure(Convert.ToBoolean(r["preview"]));
                return true;
            case "askConsent":
                ConsentPrompt.Ask(id, Str(r, "app"), Str(r, "exePath"), Str(r, "title"), Str(r, "reason"),
                    r.ContainsKey("timeoutMs") ? Convert.ToInt32(r["timeoutMs"]) : 120000);
                return Out.NoReply; // answered from the UI thread
            default: throw new Exception("unknown cmd " + cmd);
        }
    }

    static string Str(Dictionary<string, object> r, string k) { return r.ContainsKey(k) && r[k] != null ? Convert.ToString(r[k]) : ""; }

    static IntPtr H(Dictionary<string, object> r)
    {
        var h = new IntPtr(Convert.ToInt64(r["hwnd"]));
        if (!Win.IsWindow(h)) throw new Exception("window " + h + " no longer exists");
        uint pid; Win.GetWindowThreadProcessId(h, out pid);
        if (pid == Me) throw new Exception("Sidelane's own windows (consent prompts, previews) can only be used by the user.");
        return h;
    }

    static string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }

    // ---------------------------------------------------------------- detached spawn

    static int Spawn(string[] args)
    {
        var cmd = new StringBuilder();
        for (int i = 1; i < args.Length; i++) { if (cmd.Length > 0) cmd.Append(' '); cmd.Append(Quote(args[i])); }
        var si = new Win.STARTUPINFO(); si.cb = Marshal.SizeOf(si); si.dwFlags = 0x1; si.wShowWindow = 0; // SW_HIDE
        Win.PROCESS_INFORMATION pi;
        const uint DETACHED = 0x8, NEW_GROUP = 0x200, BREAKAWAY = 0x01000000;
        bool breakaway = Win.CreateProcess(null, new StringBuilder(cmd.ToString()), IntPtr.Zero, IntPtr.Zero, false, DETACHED | NEW_GROUP | BREAKAWAY,
            IntPtr.Zero, null, ref si, out pi);
        bool ok = breakaway || Win.CreateProcess(null, new StringBuilder(cmd.ToString()), IntPtr.Zero, IntPtr.Zero, false, DETACHED | NEW_GROUP,
            IntPtr.Zero, null, ref si, out pi);
        if (!ok) { Console.WriteLine(Json.Serialize(new Dictionary<string, object> { { "error", "CreateProcess failed: " + Marshal.GetLastWin32Error() } })); return 1; }
        Win.CloseHandle(pi.hThread); Win.CloseHandle(pi.hProcess);
        Console.WriteLine(Json.Serialize(new Dictionary<string, object> { { "pid", pi.dwProcessId }, { "breakaway", breakaway } }));
        return 0;
    }

    static string Quote(string a)
    {
        if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
        var sb = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in a)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') sb.Append('\\', slashes * 2 + 1); else sb.Append('\\', slashes);
            slashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', slashes * 2).Append('"');
        return sb.ToString();
    }

    // ---------------------------------------------------------------- windows

    /// <summary>
    /// Operable top-level windows: visible, titled, not cloaked (suspended UWP apps, other virtual
    /// desktops), not a transient top-level CoreWindow, and never one of our own (prompts, previews).
    /// </summary>
    static object Windows(string query)
    {
        var list = new List<object>();
        Win.EnumWindows((h, l) =>
        {
            if (!Win.IsWindowVisible(h) || Win.Cloaked(h)) return true;
            string t = Win.Text(h);
            if (t.Length == 0) return true;
            if (query != null && t.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) return true;
            string cls = Win.Cls(h);
            if (cls == "Windows.UI.Core.CoreWindow") return true;
            uint pid; Win.GetWindowThreadProcessId(h, out pid);
            if (pid == Me) return true;
            Win.RECT rc; Win.GetWindowRect(h, out rc);
            string exePath = Win.Exe(pid);
            list.Add(new Dictionary<string, object> {
                { "hwnd", h.ToInt64() }, { "title", t }, { "className", cls }, { "pid", pid },
                { "exe", Path.GetFileName(exePath) }, { "exePath", exePath }, { "elevated", Win.Elevated(pid) },
                { "minimized", Win.IsIconic(h) }, { "rect", new[] { rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top } },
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
        return Guarded(target, () => { act(); return null; });
    }

    static Dictionary<string, object> Guarded(IntPtr target, Func<object> act)
    {
        IntPtr fg0 = Win.GetForegroundWindow();
        uint input0 = Win.LastInput();
        object detail = act();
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
            { "detail", detail },
        };
    }

    // ---------------------------------------------------------------- scrolling (IAccessible2; see Scroll.cs)

    /// <summary>kind: intoView {ref, align} | pick {ref} | by {direction, pages, ref? = scroll area}.</summary>
    static object Scroll(IntPtr h, Dictionary<string, object> r)
    {
        string kind = r.ContainsKey("kind") ? (string)r["kind"] : "intoView";
        return Guarded(h, () =>
        {
            if (kind == "intoView") return Scrolling.IntoView(Resolve(h, r), r.ContainsKey("align") ? (string)r["align"] : "nearest");
            if (kind == "pick")
            {
                var item = Resolve(h, r);
                var ancestors = new List<Node>();
                string path = (string)r["ref"];
                var parts = path.Length == 0 ? new string[0] : path.Split('.');
                for (int i = 0; i < parts.Length; i++)
                    ancestors.Add(ResolvePath(h, string.Join(".", parts, 0, i)));
                return Scrolling.Pick(item, ancestors);
            }
            if (kind == "by")
            {
                string area = r.ContainsKey("ref") && r["ref"] != null ? (string)r["ref"] : null;
                string prefix = area ?? PageAreaPath(h);
                Node container = area != null ? Resolve(h, r) : ResolvePath(h, prefix); // Resolve checks the expected role/name
                var boxes = new List<Scrolling.Box>();
                var nodes = new List<object>();
                bool truncated = false;
                Walk(container, prefix, prefix.Length == 0 ? 0 : prefix.Split('.').Length, nodes, 4000, ref truncated);
                foreach (Dictionary<string, object> n in nodes)
                {
                    var rc = (int[])n["rect"];
                    boxes.Add(new Scrolling.Box { Ref = (string)n["ref"], X = rc[0], Y = rc[1], W = rc[2], H = rc[3], Name = (string)n["name"] });
                }
                double pages = r.ContainsKey("pages") ? Convert.ToDouble(r["pages"]) : 1.0;
                return Scrolling.By(container, boxes, (string)r["direction"], pages, p => ResolvePath(h, p), prefix.Length == 0 ? 0 : prefix.Split('.').Length);
            }
            throw new Exception("unknown scroll kind " + kind);
        });
    }

    static Node ResolvePath(IntPtr h, string path)
    {
        return Resolve(h, new Dictionary<string, object> { { "ref", path } });
    }

    /// <summary>The page's scroll area: the first document in the tree (web content), else the window's client.</summary>
    static string PageAreaPath(IntPtr h)
    {
        var nodes = new List<object>();
        bool truncated = false;
        Walk(new Node { Acc = Root(h), Child = 0 }, "", 0, nodes, 400, ref truncated);
        foreach (Dictionary<string, object> n in nodes)
            if (Convert.ToInt32(n["role"]) == 15 /* ROLE_SYSTEM_DOCUMENT */) return (string)n["ref"];
        return "";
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
            uint pid; Win.GetWindowThreadProcessId(w, out pid);
            if (pid == Me) continue; // our small previews / prompts do not make Chromium stop rendering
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

    const int MaxEdge = 1600, MaxPngBytes = 1500000;

    /// <summary>
    /// PrintWindow(PW_RENDERFULLCONTENT): the window's own current content even when covered; never activates.
    /// Bounded for the agent's context: long edge at most 1600 px, PNG or (if still large) JPEG.
    /// </summary>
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
                bool ok = Win.PrintWindow(h, hdc, 2);
                g.ReleaseHdc(hdc);
                if (!ok) throw new Exception("PrintWindow failed");
            }
            double scale = Math.Min(1.0, (double)MaxEdge / Math.Max(w, hgt));
            int ow = Math.Max(1, (int)(w * scale)), oh = Math.Max(1, (int)(hgt * scale));
            using (var outBmp = scale < 1.0 ? new Bitmap(ow, oh, PixelFormat.Format24bppRgb) : null)
            {
                Bitmap img = bmp;
                if (outBmp != null)
                {
                    using (var g = Graphics.FromImage(outBmp)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(bmp, 0, 0, ow, oh); }
                    img = outBmp;
                }
                string mime = "image/png";
                byte[] data;
                using (var ms = new MemoryStream()) { img.Save(ms, ImageFormat.Png); data = ms.ToArray(); }
                if (data.Length > MaxPngBytes)
                {
                    var jpeg = Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.MimeType == "image/jpeg");
                    var p = new EncoderParameters(1); p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
                    using (var ms = new MemoryStream()) { img.Save(ms, jpeg, p); data = ms.ToArray(); }
                    mime = "image/jpeg";
                }
                return new Dictionary<string, object> {
                    { "png", Convert.ToBase64String(data) }, { "mime", mime }, { "width", ow }, { "height", oh }, { "scale", scale } };
            }
        }
    }
}
