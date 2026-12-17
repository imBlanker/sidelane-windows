// Sidelane wheel / touchpad lab (Windows).
//
// Question: which channels can SCROLL a Chromium-based window (WeChatAppEx mini-programs, Electron,
// Chrome) - page, inner scrollers, horizontal, picker columns, touchpad-like smooth scrolling, pinch -
// WITHOUT activating it? Candidates: posted WM_MOUSEWHEEL / WM_MOUSEHWHEEL (to the top-level window or
// the render widget child), MK_CONTROL wheel (= pinch), IAccessible2 scrollTo / scrollToPoint.
//
// Safety: like FocusLab, everything runs on a freshly created, invisible Win32 desktop; the launcher
// verifies the foreground window of the user's desktop is unchanged.
//
// Build/run: native/win/lab/run-wheellab.ps1
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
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
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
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
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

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


/// <summary>IAccessible2 through QueryService on Chromium's MSAA objects (raw vtable calls; no type library needed).</summary>
static class Win { [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out N.RECT r); public static string RectOf(IntPtr h) { N.RECT r; GetWindowRect(h, out r); return r.L + "," + r.T + "," + r.R + "," + r.B; } }

static class IA2
{
    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj); }
    static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
    static readonly Guid IID_IAccessible2 = new Guid("E89F726E-C4F4-4c19-BB19-B647D7FA8478");
    // vtable: IUnknown(3) + IDispatch(4) + IAccessible(21) = 28; IA2: nRelations, relation, relations, role, scrollTo(32), scrollToPoint(33)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ScrollToFn(IntPtr self, int type);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ScrollToPointFn(IntPtr self, int coordType, int x, int y);

    static IntPtr Get(IAccessible acc)
    {
        var sp = acc as IServiceProvider;
        if (sp == null) throw new Exception("no IServiceProvider");
        Guid s = IID_IAccessible, r = IID_IAccessible2; IntPtr p;
        int hr = sp.QueryService(ref s, ref r, out p);
        if (hr != 0 || p == IntPtr.Zero) throw new Exception("no IAccessible2, hr=0x" + hr.ToString("X"));
        return p;
    }
    static T Slot<T>(IntPtr p, int i) { return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), i * IntPtr.Size), typeof(T)); }
    public static int ScrollTo(IAccessible acc, int type)
    {
        IntPtr p = Get(acc);
        try { return Slot<ScrollToFn>(p, 32)(p, type); } finally { Marshal.Release(p); }
    }
    public static int ScrollToPoint(IAccessible acc, int x, int y)
    {
        IntPtr p = Get(acc);
        try { return Slot<ScrollToPointFn>(p, 33)(p, 0 /* IA2_COORDTYPE_SCREEN_RELATIVE */, x, y); } finally { Marshal.Release(p); }
    }
}

static class Program
{
    // Detector page (same idea as FocusLab): window B holds activation; fe counts activations of this window.
    const string PAGE = @"<!doctype html><meta charset=utf-8><title>LAB init</title>
<style>body{margin:0;font:16px sans-serif}
#h{position:absolute;left:20px;top:20px;width:300px;height:60px;overflow-x:scroll;white-space:nowrap;background:#eef}
#p{position:absolute;left:360px;top:20px;width:120px;height:200px;overflow-y:scroll;scroll-snap-type:y mandatory;background:#efe}
#p div{height:40px;line-height:40px;text-align:center;scroll-snap-align:center}
#p .pad{height:80px;scroll-snap-align:none}
#z{position:absolute;left:20px;top:120px;width:300px;height:100px;background:#fee}</style>
<div id=h aria-label=hscroll><span style='display:inline-block;width:1700px'>wide content</span><span>far right</span></div>
<div id=p aria-label=picker><div class=pad></div></div>
<div id=z aria-label=zoomarea>zoom area</div>
<button id=ob style='position:absolute;left:520px;top:20px' onclick='openB()'>open B</button>
<script>
var w=null;function openB(){w=window.open('about:blank','B','popup,width=300,height=200,left=600,top=400');}
setInterval(function(){if(w&&!w.closed&&document.hasFocus())w.focus();},1200);
for(var y=1990;y<=2030;y++){var d=document.createElement('div');d.textContent=y;d.setAttribute('role','option');p.appendChild(d);}
var pe=document.createElement('div');pe.className='pad';p.appendChild(pe);
var c={fe:0,wh:0,wc:0,ts:0,pz:0};
addEventListener('focus',function(){c.fe++});
addEventListener('wheel',function(e){c.wh++;if(e.ctrlKey){c.wc++;e.preventDefault();}},{passive:false});
z.addEventListener('wheel',function(e){if(e.ctrlKey)c.pz+=e.deltaY;},{passive:true});
['touchstart','pointerdown'].forEach(function(t){addEventListener(t,function(){c.ts++},true)});
function pv(){return 1990+Math.round(p.scrollTop/40);}
setInterval(function(){document.title='LAB bw='+(w&&!w.closed?1:0)+' hf='+(document.hasFocus()?1:0)+' fe='+c.fe+' sy='+Math.round(scrollY)+' hx='+Math.round(h.scrollLeft)+' pv='+pv()+' wh='+c.wh+' wc='+c.wc+' pz='+Math.round(c.pz)+' ts='+c.ts+' zoom='+Math.round(devicePixelRatio*100)},100);
</script><div style='height:2400px'></div><p>deep marker</p><div style='height:600px'></div>";

    static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "probe") return Probe(args[1], args[2]);
        if (args.Length < 1) { Console.Error.WriteLine("usage: WheelLab.exe <chrome.exe> [out.jsonl]"); return 2; }
        return Launch(args[0], args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "sidelane-wheellab.jsonl"));
    }

    // Runs on the user's desktop: creates the invisible lab desktop and runs the probe inside it.
    static int Launch(string chrome, string outFile)
    {
        IntPtr userFg0 = N.GetForegroundWindow();
        uint input0 = N.LastInput();
        string desk = "sidelane-wheellab-" + Process.GetCurrentProcess().Id;
        IntPtr hd = N.CreateDesktop(desk, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (hd == IntPtr.Zero) { Console.Error.WriteLine("CreateDesktop failed: " + Marshal.GetLastWin32Error()); return 1; }
        try
        {
            var si = new N.STARTUPINFO(); si.cb = Marshal.SizeOf(si); si.lpDesktop = desk;
            N.PROCESS_INFORMATION pi;
            string self = Process.GetCurrentProcess().MainModule.FileName;
            string cmd = "\"" + self + "\" probe \"" + chrome + "\" \"" + outFile + "\"";
            if (!N.CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi))
            { Console.Error.WriteLine("CreateProcess failed: " + Marshal.GetLastWin32Error()); return 1; }
            if (N.WaitForSingleObject(pi.hProcess, 240000) != 0) { N.TerminateProcess(pi.hProcess, 1); Console.Error.WriteLine("probe timed out"); }
        }
        finally { N.CloseDesktop(hd); }
        IntPtr userFg1 = N.GetForegroundWindow();
        bool userActive = N.LastInput() != input0;
        Console.WriteLine(File.Exists(outFile) ? File.ReadAllText(outFile) : "(no output)");
        string verdict = userFg0 == userFg1 ? "unchanged" : (userActive ? "changed-by-user-input" : "CHANGED-WITHOUT-USER-INPUT");
        Console.WriteLine("{\"userDesktopForeground\":\"" + verdict + "\"}");
        return 0;
    }

    static StreamWriter log;
    static IntPtr hw, rwh;
    static AutomationElement root;
    static void Log(string json) { log.WriteLine(json); }
    static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }

    const uint WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E, MK_CONTROL = 0x8;

    static IntPtr WheelW(int delta, uint keys) { return new IntPtr((delta << 16) | (int)(keys & 0xFFFF)); }

    static System.Windows.Rect Rect(string name) { return Find(name, null).Current.BoundingRectangle; }

    static int Probe(string chrome, string outFile)
    {
        N.SetProcessDPIAware();
        log = new StreamWriter(outFile, false, new UTF8Encoding(false)); log.AutoFlush = true;
        string tmp = Path.Combine(Path.GetTempPath(), "sidelane-wheellab-chrome-" + Process.GetCurrentProcess().Id);
        Process browser = null;
        try
        {
            string pageFile = Path.Combine(Path.GetTempPath(), "sidelane-wheellab-" + Process.GetCurrentProcess().Id + ".html"); File.WriteAllText(pageFile, PAGE, new UTF8Encoding(false)); string url = new Uri(pageFile).AbsoluteUri;
            browser = Process.Start(chrome, "--user-data-dir=\"" + tmp + "\" --no-first-run --no-default-browser-check --disable-gpu " +
                "--force-renderer-accessibility --disable-popup-blocking --window-position=0,0 --window-size=900,700 --app=" + url);
            for (int i = 0; i < 150 && hw == IntPtr.Zero; i++)
            {
                N.EnumWindows((h, l) => { if (N.Text(h).StartsWith("LAB ")) { hw = h; return false; } return true; }, IntPtr.Zero);
                Thread.Sleep(100);
            }
            if (hw == IntPtr.Zero) { Log("{\"error\":\"chrome window not found\"}"); return 1; }
            Thread.Sleep(1500);
            N.EnumChildWindows(hw, (h, l) => { if (N.Cls(h) == "Chrome_RenderWidgetHostHWND") rwh = h; return true; }, IntPtr.Zero);
            root = AutomationElement.FromHandle(hw);
            Log("{\"setup\":\"ok\",\"renderWidgetHost\":" + (rwh != IntPtr.Zero ? "true" : "false") + "}");
            ByName("open B").accDoDefaultAction(0); // like the A/B lab: B then takes activation reliably
            Thread.Sleep(2500);
            Log("{\"detector\":\"window B opened\",\"targetInactive\":" + (WaitInactive() ? "true" : "false") + "}");

            for (int round = 1; round <= 2; round++)
            {
                Run("control: nothing", () => { });
                Run("posted WM_MOUSEWHEEL -> top-level (page)", () =>
                {
                    var r = Rect("zoomarea");
                    N.PostMessage(hw, WM_MOUSEWHEEL, WheelW(-120, 0), N.MakeLParam((int)r.X + 10, (int)r.Y + 50));
                });
                Run("IA2 scrollTo(ANYWHERE) picker item " + (2010 + round), () => Log("{\"hr\":" + IA2.ScrollTo(ByName((2010 + round).ToString()), 6) + "}"));
                Run("IA2 scrollToPoint: picker item " + (2000 + round) + " to the center row", () =>
                {
                    var p = Rect("picker");
                    Log("{\"hr\":" + IA2.ScrollToPoint(ByName((2000 + round).ToString()), (int)p.X, (int)(p.Y + 80)) + "}");
                });
                Run("IA2 scrollTo(TOP_LEFT) deep page marker", () => Log("{\"hr\":" + IA2.ScrollTo(ByName("deep marker"), 0) + "}"));
                Run("IA2 scrollTo(ANYWHERE) horizontal 'far right'", () => Log("{\"hr\":" + IA2.ScrollTo(ByName("far right"), 6) + "}"));
                Run("UIA ScrollPattern.Scroll (picker, small increment)", () =>
                {
                    object sp;
                    var e = Find("picker", null);
                    if (!e.TryGetCurrentPattern(ScrollPattern.Pattern, out sp)) throw new Exception("no ScrollPattern");
                    ((ScrollPattern)sp).Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                });
                Run("UIA ScrollItemPattern.ScrollIntoView (2025)", () =>
                {
                    object si;
                    var e = Find("2025", null);
                    if (!e.TryGetCurrentPattern(ScrollItemPattern.Pattern, out si)) throw new Exception("no ScrollItemPattern");
                    ((ScrollItemPattern)si).ScrollIntoView();
                });            }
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

    /// <summary>Depth-first MSAA search by accessible name (independent of visibility / scroll position).</summary>
    static IAccessible ByName(string name)
    {
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        IAccessible root;
        if (N.AccessibleObjectFromWindow(hw, 0xFFFFFFFC, ref iid, out root) != 0 || root == null) throw new Exception("no IAccessible for window");
        var found = Dfs(root, name, 0);
        if (found == null) throw new Exception("MSAA element not found: " + name);
        return found;
    }
    static IAccessible Dfs(IAccessible acc, string name, int depth)
    {
        string n = ""; try { n = acc.get_accName(0); } catch { }
        if (n == name) return acc;
        if (depth > 60) return null;
        int count = 0; try { count = acc.accChildCount; } catch { }
        if (count <= 0) return null;
        var kids = new object[count]; int got;
        if (MsaaChildren(acc, 0, count, kids, out got) != 0) return null;
        for (int i = 0; i < got; i++) { var a = kids[i] as IAccessible; if (a == null) continue; var r = Dfs(a, name, depth + 1); if (r != null) return r; }
        return null;
    }
    [DllImport("oleacc.dll", EntryPoint = "AccessibleChildren")] static extern int MsaaChildren(IAccessible parent, int start, int count, [Out] object[] children, out int obtained);
    /// <summary>MSAA hit test from the window's own accessible root, then act on the IAccessible found.</summary>
    static void MsaaAt(AutomationElement e, Action<IAccessible, object> act)
    {
        var r = e.Current.BoundingRectangle;
        int x = (int)(r.X + r.Width / 2), y = (int)(r.Y + r.Height / 2);
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        IAccessible acc;
        if (N.AccessibleObjectFromWindow(hw, 0xFFFFFFFC, ref iid, out acc) != 0 || acc == null) throw new Exception("no IAccessible for window");
        object child = 0;
        for (int depth = 0; depth < 64; depth++)
        {
            object hit = acc.accHitTest(x, y);
            if (hit is IAccessible) { acc = (IAccessible)hit; child = 0; continue; }
            if (hit is int && (int)hit != 0) child = hit;
            break;
        }
        Log("{\"msaa\":\"" + Esc(acc.get_accName(child)) + "\"}");
        act(acc, child);
    }

    static int Num(string title, string key)
    {
        int i = title.IndexOf(" " + key + "=");
        if (i < 0) return -1;
        int s = i + key.Length + 2, j = title.IndexOf(' ', s);
        int v; return int.TryParse(j < 0 ? title.Substring(s) : title.Substring(s, j - s), out v) ? v : -1;
    }

    static bool WaitInactive()
    {
        for (int i = 0; i < 80; i++) { if (N.Text(hw).Contains("hf=0")) return true; Thread.Sleep(100); }
        return false;
    }

    static void Run(string name, Action act)
    {
        bool inactive = WaitInactive();
        Thread.Sleep(300);
        string s0 = N.Text(hw);
        string err = null;
        try { act(); } catch (Exception e) { err = e.Message; }
        Thread.Sleep(250);
        string sQuick = N.Text(hw);
        Thread.Sleep(2000);
        string s1 = N.Text(hw);
        bool activated = Num(s1, "fe") > Num(s0, "fe") || sQuick.Contains("hf=1");
        Log("{\"method\":\"" + Esc(name) + "\",\"targetWasInactive\":" + (inactive ? "true" : "false") +
            ",\"ACTIVATED\":" + (activated ? "true" : "false") +
            ",\"before\":\"" + Esc(s0) + "\",\"after\":\"" + Esc(s1) + "\"" + (err != null ? ",\"error\":\"" + Esc(err) + "\"" : "") + "}");
    }
}




