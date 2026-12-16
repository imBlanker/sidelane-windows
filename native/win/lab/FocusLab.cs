// Sidelane focus-safety lab (Windows).
//
// Question: which background-input methods can drive a Chromium-based window (Chrome, Edge,
// WeChatAppEx mini-programs, Electron...) WITHOUT activating it, i.e. without stealing the
// user's keyboard focus?
//
// Safety: every experiment runs on a freshly created, invisible Win32 desktop. Whatever gets
// activated there cannot affect the user's desktop. The launcher verifies that the foreground
// window of the user's desktop is the same before and after.
//
// Build: csc /nologo /out:FocusLab.exe /r:UIAutomationClient.dll /r:UIAutomationTypes.dll
//        /r:WindowsBase.dll /r:System.Windows.Forms.dll /r:Accessibility.dll FocusLab.cs
// Run:   FocusLab.exe <path-to-chrome.exe> [out.jsonl]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Accessibility;

static class N
{
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr devmode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    public static uint LastInput() { var li = new LASTINPUTINFO(); li.cbSize = (uint)Marshal.SizeOf(li); GetLastInputInfo(ref li); return li.dwTime; }
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("oleacc.dll")] public static extern int AccessibleObjectFromPoint(POINT pt, [MarshalAs(UnmanagedType.Interface)] out IAccessible acc, [MarshalAs(UnmanagedType.Struct)] out object child);
    [DllImport("oleacc.dll")] public static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible acc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PostMessageW")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] public static extern bool TerminateProcess(IntPtr h, uint code);

    public static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static string Cls(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static IntPtr MakeLParam(int x, int y) { return new IntPtr((y << 16) | (x & 0xFFFF)); }
}

static class Program
{
    const string PAGE = @"<!doctype html><meta charset=utf-8><title>LAB init</title>
<style>body{margin:0;font:18px sans-serif}
#d{position:absolute;left:20px;top:20px;width:260px;height:60px;background:#6d28d9;color:#fff}
#b{position:absolute;left:20px;top:100px;width:200px;height:44px}
#n{position:absolute;left:20px;top:170px;width:300px;height:34px}
#t{position:absolute;left:20px;top:230px;width:260px;height:60px;background:#0a7;color:#fff}</style>
<div id=d>div with onclick</div><button id=b>real button</button><input id=n aria-label=Name>
<div id=t>tap target</div>
<button id=ob style='position:absolute;left:400px;top:20px' onclick='openB()'>open B</button>
<script>
var w=null;
function openB(){ w=window.open('about:blank','B','popup,width=300,height=200,left=500,top=400'); }
// Detector: a second window B of the same browser thread holds activation. Whenever A becomes
// active, A hands activation back to B after a moment. fe counts A's activations.
setInterval(function(){ if (w && !w.closed && document.hasFocus()) w.focus(); }, 1200);
var c={d:0,b:0,t:0,fe:0,ev:'',iv:0,ch:0};
n.addEventListener('input',function(){c.iv++}); n.addEventListener('change',function(){c.ch++});
d.addEventListener('click',function(){c.d++});
b.addEventListener('click',function(){c.b++});
t.addEventListener('touchend',function(){c.t++});
t.addEventListener('click',function(){c.t++});
['mousedown','pointerdown','touchstart','click','wheel'].forEach(function(e){document.addEventListener(e,function(){c.ev+=e[0]},true)});
addEventListener('focus',function(){c.fe++});
setInterval(function(){document.title='LAB d='+c.d+' b='+c.b+' t='+c.t+' v='+n.value+' hf='+(document.hasFocus()?1:0)+' fe='+c.fe+' iv='+c.iv+' ch='+c.ch+' sy='+Math.round(scrollY)+' ev='+c.ev.slice(-10)},100);
</script><div style='height:3000px'></div>";

    static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "probe") return Probe(args[1], args[2]);
        if (args.Length < 1) { Console.Error.WriteLine("usage: FocusLab.exe <chrome.exe> [out.jsonl]"); return 2; }
        return Launch(args[0], args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "sidelane-focuslab.jsonl"));
    }

    // Runs on the user's desktop: creates the invisible lab desktop and runs the probe inside it.
    static int Launch(string chrome, string outFile)
    {
        IntPtr userFg0 = N.GetForegroundWindow();
        uint input0 = N.LastInput();
        string desk = "sidelane-lab-" + Process.GetCurrentProcess().Id;
        IntPtr hd = N.CreateDesktop(desk, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /* GENERIC_ALL */, IntPtr.Zero);
        if (hd == IntPtr.Zero) { Console.Error.WriteLine("CreateDesktop failed: " + Marshal.GetLastWin32Error()); return 1; }
        try
        {
            var si = new N.STARTUPINFO(); si.cb = Marshal.SizeOf(si); si.lpDesktop = desk;
            N.PROCESS_INFORMATION pi;
            string self = Process.GetCurrentProcess().MainModule.FileName;
            string cmd = "\"" + self + "\" probe \"" + chrome + "\" \"" + outFile + "\"";
            if (!N.CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi))
            { Console.Error.WriteLine("CreateProcess failed: " + Marshal.GetLastWin32Error()); return 1; }
            if (N.WaitForSingleObject(pi.hProcess, 180000) != 0) { N.TerminateProcess(pi.hProcess, 1); Console.Error.WriteLine("probe timed out"); }
        }
        finally { N.CloseDesktop(hd); }
        IntPtr userFg1 = N.GetForegroundWindow();
        bool userActive = N.LastInput() != input0;
        Console.WriteLine(File.Exists(outFile) ? File.ReadAllText(outFile) : "(no output)");
        // A foreground change is only suspicious if the user did not touch keyboard/mouse meanwhile.
        string verdict = userFg0 == userFg1 ? "unchanged" : (userActive ? "changed-by-user-input" : "CHANGED-WITHOUT-USER-INPUT");
        Console.WriteLine("{\"userDesktopForeground\":\"" + verdict + "\"}");
        return 0;
    }

    static StreamWriter log;
    static IntPtr hw, userWin;
    static AutomationElement root;

    static void Log(string json) { log.WriteLine(json); }
    static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }

    // Runs inside the lab desktop.
    static int Probe(string chrome, string outFile)
    {
        N.SetProcessDPIAware();
        log = new StreamWriter(outFile, false, new UTF8Encoding(false)); log.AutoFlush = true;
        string tmp = Path.Combine(Path.GetTempPath(), "sidelane-lab-chrome-" + Process.GetCurrentProcess().Id);
        Process browser = null;
        try
        {

            string url = "data:text/html;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(PAGE));
            browser = Process.Start(chrome, "--user-data-dir=\"" + tmp + "\" --no-first-run --no-default-browser-check --disable-gpu " +
                "--force-renderer-accessibility --disable-popup-blocking --window-position=0,0 --window-size=900,700 --app=" + url);
            for (int i = 0; i < 150 && hw == IntPtr.Zero; i++)
            {
                N.EnumWindows((h, l) => { if (N.Text(h).StartsWith("LAB ")) { hw = h; return false; } return true; }, IntPtr.Zero);
                Thread.Sleep(100);
            }
            if (hw == IntPtr.Zero) { Log("{\"error\":\"chrome window not found\"}"); return 1; }
            Thread.Sleep(1500);
            root = AutomationElement.FromHandle(hw);
            var kids = new List<string>();
            N.EnumChildWindows(hw, (h, l) => { kids.Add(N.Cls(h)); return true; }, IntPtr.Zero);
            Log("{\"setup\":\"ok\",\"topClass\":\"" + N.Cls(hw) + "\",\"children\":\"" + Esc(string.Join(",", kids)) + "\"}");
            ((InvokePattern)Find("open B", ControlType.Button).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            bool inactive = WaitInactive();
            Log("{\"detector\":\"window B opened\",\"targetInactive\":" + (inactive ? "true" : "false") + ",\"title\":\"" + Esc(N.Text(hw)) + "\"}");

            // Each method runs twice; a method is only considered safe if neither run activated the target.
            for (int round = 1; round <= 2; round++)
            {
                Run("control: nothing", () => { });
                Run("PostMessage click (div onclick)", () => PostClick(hw, Find("div with onclick", null)));
                Run("PostMessage click (input) + WM_CHAR", () =>
                {
                    PostClick(hw, Find("Name", ControlType.Edit));
                    Thread.Sleep(200);
                    foreach (char ch in "王W") N.PostMessageW(hw, 0x0102, new IntPtr(ch), new IntPtr(1));
                });
                Run("PostMessage wheel", () =>
                {
                    var r = Find("tap target", null).Current.BoundingRectangle;
                    N.PostMessage(hw, 0x020A, new IntPtr(-120 << 16), N.MakeLParam((int)(r.X + 10), (int)(r.Y + 10)));
                });
                Run("MSAA accDoDefaultAction (tap target)", () => MsaaDefault(Find("tap target", null)));
                Run("MSAA accDoDefaultAction (div onclick)", () => MsaaDefault(Find("div with onclick", null)));
                Run("MSAA accDoDefaultAction (real button)", () => MsaaDefault(Find("real button", ControlType.Button)));
                Run("MSAA put_accValue (input)", () => MsaaSetValue(Find("Name", ControlType.Edit), "李四" + round));
                Run("MSAA accDoDefaultAction (input: activate)", () => MsaaDefault(Find("Name", ControlType.Edit)));
                Run("UIA ValuePattern.SetValue", () =>
                    ((ValuePattern)Find("Name", ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).SetValue("张三" + round));
                Run("UIA InvokePattern (button)", () =>
                    ((InvokePattern)Find("real button", ControlType.Button).GetCurrentPattern(InvokePattern.Pattern)).Invoke());
                Run("UIA SetFocus (expected to ACTIVATE)", () => Find("Name", ControlType.Edit).SetFocus());
            }
            Run("UIA ScrollPattern / ScrollItem", () =>
            {
                object sp;
                var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                if (doc != null && doc.TryGetCurrentPattern(ScrollPattern.Pattern, out sp)) ((ScrollPattern)sp).ScrollVertical(ScrollAmount.LargeIncrement);
                else throw new Exception("no ScrollPattern on document");
            });
        }
        catch (Exception e) { Log("{\"fatal\":\"" + Esc(e.ToString()) + "\"}"); }
        finally
        {
            if (browser != null) try { Process.Start("taskkill", "/T /F /PID " + browser.Id).WaitForExit(5000); } catch { }
            Thread.Sleep(500);
            try { Directory.Delete(tmp, true); } catch { }
            log.Dispose();
        }
        return 0;
    }

    static AutomationElement Find(string name, ControlType type)
    {
        Condition c = new PropertyCondition(AutomationElement.NameProperty, name);
        if (type != null) c = new AndCondition(c, new PropertyCondition(AutomationElement.ControlTypeProperty, type));
        var e = root.FindFirst(TreeScope.Descendants, c);
        if (e == null) throw new Exception("element not found: " + name);
        return e;
    }

    static void PostClick(IntPtr target, AutomationElement e)
    {
        var r = e.Current.BoundingRectangle;
        var p = new N.POINT { X = (int)(r.X + r.Width / 2), Y = (int)(r.Y + r.Height / 2) };
        N.ScreenToClient(target, ref p);
        IntPtr lp = N.MakeLParam(p.X, p.Y);
        N.PostMessage(target, 0x0200, IntPtr.Zero, lp);     // WM_MOUSEMOVE
        N.PostMessage(target, 0x0201, new IntPtr(1), lp);   // WM_LBUTTONDOWN
        N.PostMessage(target, 0x0202, IntPtr.Zero, lp);     // WM_LBUTTONUP
    }

    /// <summary>MSAA hit test from the window's own accessible root (independent of z-order), then accDoDefaultAction.</summary>
    static void MsaaDefault(AutomationElement e) { MsaaAt(e, (acc, child) => acc.accDoDefaultAction(child)); }

    static void MsaaSetValue(AutomationElement e, string v) { MsaaAt(e, (acc, child) => acc.set_accValue(child, v)); }

    static void MsaaAt(AutomationElement e, Action<IAccessible, object> act)
    {
        var r = e.Current.BoundingRectangle;
        int x = (int)(r.X + r.Width / 2), y = (int)(r.Y + r.Height / 2);
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        IAccessible acc;
        if (N.AccessibleObjectFromWindow(hw, 0xFFFFFFFC /* OBJID_CLIENT */, ref iid, out acc) != 0 || acc == null) throw new Exception("no IAccessible for window");
        object child = 0;
        for (int depth = 0; depth < 64; depth++)
        {
            object hit = acc.accHitTest(x, y);
            if (hit is IAccessible) { acc = (IAccessible)hit; child = 0; continue; }
            if (hit is int && (int)hit != 0) child = hit;
            break;
        }
        string da = "";
        try { da = acc.get_accDefaultAction(child); } catch { }
        Log("{\"msaa\":\"" + Esc(acc.get_accName(child)) + "\",\"defaultAction\":\"" + Esc(da) + "\"}");
        act(acc, child);
    }

    static int Fe(string title)
    {
        int i = title.IndexOf(" fe=");
        if (i < 0) return -1;
        int j = title.IndexOf(' ', i + 4);
        return int.Parse(j < 0 ? title.Substring(i + 4) : title.Substring(i + 4, j - i - 4));
    }

    static bool WaitInactive()
    {
        // The page hands activation to window B every 1.2 s while it is active; wait for that.
        for (int i = 0; i < 80; i++) { if (N.Text(hw).Contains("hf=0")) return true; Thread.Sleep(100); }
        return false;
    }

    static void Run(string name, Action act)
    {
        bool inactive = WaitInactive();
        Thread.Sleep(300);
        string s0 = N.Text(hw);
        int fe0 = Fe(s0);
        string err = null;
        try { act(); } catch (Exception e) { err = e.Message; }
        // Sample quickly (before the page hands activation back to B) and again later (fe is cumulative).
        Thread.Sleep(250);
        string sQuick = N.Text(hw);
        Thread.Sleep(900);
        string s1 = N.Text(hw);
        bool activated = Fe(s1) > fe0 || sQuick.Contains("hf=1");
        Log("{\"method\":\"" + Esc(name) + "\",\"targetWasInactive\":" + (inactive ? "true" : "false") +
            ",\"ACTIVATED\":" + (activated ? "true" : "false") +
            ",\"before\":\"" + Esc(s0) + "\",\"after\":\"" + Esc(s1) + "\"" + (err != null ? ",\"error\":\"" + Esc(err) + "\"" : "") + "}");
    }
}
