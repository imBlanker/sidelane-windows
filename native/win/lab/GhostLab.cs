// Sidelane "ghost mode" lab (Windows).
//
// Question: Chromium-based apps throttle a window that is minimized or fully covered (rendering,
// requestAnimationFrame and timers stop or slow down), so background actions lag or get lost.
// Can we keep such a window "visible" for the app while it stays invisible and click-through for
// the user, without ever activating it?
//
// Ghost mode: WS_EX_LAYERED | WS_EX_TRANSPARENT, alpha 1/255, HWND_TOPMOST (SWP_NOACTIVATE), and a
// minimized window restored with SW_SHOWNOACTIVATE. Restore = the exact reverse.
//
// Method: our own Chrome window (never the user's apps) is started MINIMIZED and NOT activated; the
// page reports requestAnimationFrame and timer rates, visibilityState and click latency in its title.
// The user's foreground window and last-input time are checked around every step.
//
// Build: csc /nologo /codepage:65001 /out:GhostLab.exe /r:Accessibility.dll GhostLab.cs
// Run:   GhostLab.exe <chrome.exe>
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Accessibility;

static class G
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr v);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    [DllImport("oleacc.dll")] public static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible acc);
    [DllImport("oleacc.dll")] public static extern int AccessibleChildren(IAccessible p, int start, int count, [Out] object[] kids, out int got);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8;
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    public const int SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
    public const uint LWA_ALPHA = 0x2;

    public static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static uint LastInput() { var li = new LASTINPUTINFO(); li.cbSize = (uint)Marshal.SizeOf(li); GetLastInputInfo(ref li); return li.dwTime; }
}

static class Lab
{
    const string PAGE = @"<!doctype html><meta charset=utf-8><title>GHOST init</title>
<style>body{margin:0;font:18px sans-serif} #t{width:300px;height:80px;background:#0a7;color:#fff;margin:20px}</style>
<div id=t>tap target</div>
<script>
var raf=0, tick=0, rafRate=0, tickRate=0, clicks=0, lastClickAt=0;
function loop(){ raf++; requestAnimationFrame(loop); } requestAnimationFrame(loop);
setInterval(function(){ tick++; }, 50);
t.addEventListener('click', function(){ clicks++; lastClickAt=Date.now(); });
setInterval(function(){
  rafRate=raf; tickRate=tick; raf=0; tick=0;
  document.title='GHOST raf='+rafRate+' tick='+tickRate+' vis='+document.visibilityState+' clicks='+clicks+' at='+lastClickAt;
}, 1000);
</script>";

    static IntPtr fg0; static uint input0;
    static void Log(string s) { Console.WriteLine(s); }

    static string Guard()
    {
        bool fgSame = G.GetForegroundWindow() == fg0;
        bool userInput = G.LastInput() != input0;
        return "userForegroundUnchanged=" + fgSame + (userInput ? " (user input happened)" : "");
    }

    static void Measure(IntPtr h, string label, int seconds = 3)
    {
        Thread.Sleep(seconds * 1000);
        Log(string.Format("{0,-34} iconic={1,-5} title=[{2}] {3}", label, G.IsIconic(h), G.Text(h), Guard()));
    }

    static IAccessible FindByName(IAccessible acc, string name, int depth)
    {
        if (depth > 40) return null;
        int n = 0; try { n = acc.accChildCount; } catch { }
        if (n <= 0) return null;
        var kids = new object[n]; int got;
        if (G.AccessibleChildren(acc, 0, n, kids, out got) != 0) return null;
        for (int i = 0; i < got; i++)
        {
            var a = kids[i] as IAccessible;
            if (a == null) continue;
            string nm = ""; try { nm = a.get_accName(0); } catch { }
            if (nm == name) return a;
            var r = FindByName(a, name, depth + 1);
            if (r != null) return r;
        }
        return null;
    }

    static long ClickAndTime(IntPtr h)
    {
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        IAccessible root;
        if (G.AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref iid, out root) != 0) return -2;
        var target = FindByName(root, "tap target", 0);
        if (target == null) return -3;
        string before = G.Text(h);
        int c0 = ParseClicks(before);
        var sw = Stopwatch.StartNew();
        target.accDoDefaultAction(0);
        // the title is refreshed once per second; read the page's own click counter
        while (sw.ElapsedMilliseconds < 15000)
        {
            if (ParseClicks(G.Text(h)) > c0) return sw.ElapsedMilliseconds;
            Thread.Sleep(20);
        }
        return -1;
    }

    static int ParseClicks(string t) { int i = t.IndexOf("clicks="); if (i < 0) return -1; int j = t.IndexOf(' ', i); return int.Parse(j < 0 ? t.Substring(i + 7) : t.Substring(i + 7, j - i - 7)); }

    struct Saved { public long ex; public bool layered; public byte alpha; public uint lflags, key; public bool iconic, topmost; }

    static Saved Ghost(IntPtr h)
    {
        var s = new Saved();
        s.ex = G.GetWindowLongPtr(h, G.GWL_EXSTYLE).ToInt64();
        s.layered = (s.ex & G.WS_EX_LAYERED) != 0;
        if (s.layered) G.GetLayeredWindowAttributes(h, out s.key, out s.alpha, out s.lflags);
        s.iconic = G.IsIconic(h);
        s.topmost = (s.ex & G.WS_EX_TOPMOST) != 0;
        // 1) invisible + click-through FIRST, so nothing ever flashes
        G.SetWindowLongPtr(h, G.GWL_EXSTYLE, new IntPtr(s.ex | G.WS_EX_LAYERED | G.WS_EX_TRANSPARENT));
        G.SetLayeredWindowAttributes(h, 0, 1, G.LWA_ALPHA);
        // 2) un-minimize without activation
        if (s.iconic) G.ShowWindow(h, G.SW_SHOWNOACTIVATE);
        // 3) above everything (nothing can occlude it), without activation
        G.SetWindowPos(h, G.HWND_TOPMOST, 0, 0, 0, 0, G.SWP_NOMOVE | G.SWP_NOSIZE | G.SWP_NOACTIVATE);
        return s;
    }

    static void Unghost(IntPtr h, Saved s)
    {
        if (!s.topmost) G.SetWindowPos(h, G.HWND_NOTOPMOST, 0, 0, 0, 0, G.SWP_NOMOVE | G.SWP_NOSIZE | G.SWP_NOACTIVATE);
        if (s.iconic) G.ShowWindow(h, G.SW_SHOWMINNOACTIVE); // still invisible while it animates
        if (s.layered) G.SetLayeredWindowAttributes(h, s.key, s.alpha, s.lflags);
        G.SetWindowLongPtr(h, G.GWL_EXSTYLE, new IntPtr(s.ex));
        G.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, G.SWP_NOMOVE | G.SWP_NOSIZE | G.SWP_NOACTIVATE | G.SWP_FRAMECHANGED | 0x4 /*NOZORDER*/);
    }

    /// <summary>
    /// "launch" mode for end-to-end tests: start a minimized, non-activated test window, watching the
    /// user's foreground every 20 ms; if the new window ever takes it, kill it at once and fail.
    /// Prints {"pid":..,"hwnd":..} and leaves the window running.
    /// </summary>
    static int Launch(string chrome, string profile, string title)
    {
        IntPtr fg = G.GetForegroundWindow();
        string page = "<!doctype html><meta charset=utf-8><title>" + title + "</title><button id=b>Real button</button>" +
            "<script>var raf=0,r=0,c=0;(function l(){raf++;requestAnimationFrame(l)})();b.addEventListener('click',function(){c++});" +
            "setInterval(function(){r=raf;raf=0;document.title='" + title + " raf='+r+' clicks='+c+' vis='+document.visibilityState},500);</script>";
        string url = "data:text/html;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(page));
        var si = new G.STARTUPINFO(); si.cb = Marshal.SizeOf(si); si.dwFlags = 0x1; si.wShowWindow = (short)G.SW_SHOWMINNOACTIVE;
        G.PROCESS_INFORMATION pi;
        string cmd = "\"" + chrome + "\" --user-data-dir=\"" + profile + "\" --no-first-run --no-default-browser-check --force-renderer-accessibility --app=" + url;
        if (!G.CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi)) { Console.Error.WriteLine("CreateProcess failed"); return 1; }
        IntPtr h = IntPtr.Zero;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 15000)
        {
            IntPtr now = G.GetForegroundWindow();
            if (now != fg && G.Text(now).StartsWith(title))
            {
                Process.Start("taskkill", "/T /F /PID " + pi.dwProcessId).WaitForExit(3000);
                Console.Error.WriteLine("ABORTED: the test window took the foreground after " + sw.ElapsedMilliseconds + " ms; killed it");
                return 2;
            }
            if (h == IntPtr.Zero)
                G.EnumWindows((w, l) => { if (G.Text(w).StartsWith(title)) { h = w; return false; } return true; }, IntPtr.Zero);
            if (h != IntPtr.Zero && sw.ElapsedMilliseconds > 4000) break; // settled
            Thread.Sleep(20);
        }
        if (h == IntPtr.Zero) { Process.Start("taskkill", "/T /F /PID " + pi.dwProcessId).WaitForExit(3000); Console.Error.WriteLine("window not found"); return 1; }
        if (!G.IsIconic(h)) G.ShowWindow(h, G.SW_SHOWMINNOACTIVE);
        Console.WriteLine("{\"pid\":" + pi.dwProcessId + ",\"hwnd\":" + h.ToInt64() + ",\"iconic\":" + (G.IsIconic(h) ? "true" : "false") + "}");
        return 0;
    }

    static int Main(string[] args)
    {
        G.SetProcessDPIAware();
        if (args.Length >= 4 && args[0] == "launch") return Launch(args[1], args[2], args[3]);
        string chrome = args[0];
        string tmp = Path.Combine(Path.GetTempPath(), "sidelane-ghostlab-" + Process.GetCurrentProcess().Id);
        fg0 = G.GetForegroundWindow(); input0 = G.LastInput();
        Log("user foreground: [" + G.Text(fg0) + "]");

        string url = "data:text/html;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(PAGE));
        var si = new G.STARTUPINFO(); si.cb = Marshal.SizeOf(si);
        si.dwFlags = 0x1; /* STARTF_USESHOWWINDOW */ si.wShowWindow = (short)G.SW_SHOWMINNOACTIVE; // start minimized, not activated
        G.PROCESS_INFORMATION pi;
        string cmd = "\"" + chrome + "\" --user-data-dir=\"" + tmp + "\" --no-first-run --no-default-browser-check --force-renderer-accessibility --app=" + url;
        if (!G.CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi)) { Log("CreateProcess failed"); return 1; }
        IntPtr h = IntPtr.Zero;
        try
        {
            for (int i = 0; i < 150 && h == IntPtr.Zero; i++)
            {
                G.EnumWindows((w, l) => { if (G.Text(w).StartsWith("GHOST")) { h = w; return false; } return true; }, IntPtr.Zero);
                Thread.Sleep(100);
            }
            if (h == IntPtr.Zero) { Log("window not found"); return 1; }
            if (!G.IsIconic(h)) { G.ShowWindow(h, G.SW_SHOWMINNOACTIVE); }
            Measure(h, "1. minimized (baseline)", 4);
            Log("   click latency while minimized: " + ClickAndTime(h) + " ms");
            Measure(h, "   after the click", 2);

            var saved = Ghost(h);
            Measure(h, "2. ghosted (alpha 1, topmost)", 3);
            Log("   click latency while ghosted: " + ClickAndTime(h) + " ms");
            Measure(h, "   after the click", 2);

            Unghost(h, saved);
            long ex = G.GetWindowLongPtr(h, G.GWL_EXSTYLE).ToInt64();
            Measure(h, "3. restored (minimized again)", 3);
            Log("   restored: iconic=" + G.IsIconic(h) + " exStyle " + (ex == saved.ex ? "identical" : "DIFFERENT") + " topmost=" + ((ex & G.WS_EX_TOPMOST) != 0));
        }
        finally
        {
            try { Process.Start("taskkill", "/T /F /PID " + pi.dwProcessId).WaitForExit(5000); } catch { }
            Thread.Sleep(500);
            try { Directory.Delete(tmp, true); } catch { }
            Log("final: " + Guard());
        }
        return 0;
    }
}
