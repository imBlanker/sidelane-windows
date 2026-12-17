// Run a command on a fresh invisible desktop and report whether the user's foreground changed meanwhile.
// Usage: HiddenRun.exe <timeoutSeconds> <command line...>
using System;
using System.Runtime.InteropServices;
using System.Text;

static class HiddenRun
{
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr devmode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] struct LII { public uint cb; public uint t; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LII l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SI { public int cb; public string r; public string desk; public string title; public int x, y, w, h, cx, cy, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr hp, ht; public int pid, tid; }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inh, uint flags, IntPtr env, string cwd, ref SI si, out PI pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint c);

    static uint LastInput() { var l = new LII(); l.cb = 8; GetLastInputInfo(ref l); return l.t; }

    static int Main(string[] args)
    {
        int secs = int.Parse(args[0]);
        var cmd = new StringBuilder();
        for (int i = 1; i < args.Length; i++) { if (cmd.Length > 0) cmd.Append(' '); cmd.Append(args[i].IndexOf(' ') >= 0 ? "\"" + args[i] + "\"" : args[i]); }
        IntPtr fg0 = GetForegroundWindow(); uint in0 = LastInput();
        string name = "sidelane-ab-" + System.Diagnostics.Process.GetCurrentProcess().Id;
        IntPtr d = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (d == IntPtr.Zero) { Console.Error.WriteLine("CreateDesktop failed " + Marshal.GetLastWin32Error()); return 1; }
        try
        {
            var si = new SI(); si.cb = Marshal.SizeOf(si); si.desk = name;
            PI pi;
            if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi))
            { Console.Error.WriteLine("CreateProcess failed " + Marshal.GetLastWin32Error()); return 1; }
            if (WaitForSingleObject(pi.hp, (uint)secs * 1000) != 0) { TerminateProcess(pi.hp, 1); Console.WriteLine("{\"timeout\":true}"); }
        }
        finally { CloseDesktop(d); }
        IntPtr fg1 = GetForegroundWindow();
        Console.WriteLine("{\"userDesktopForeground\":\"" + (fg0 == fg1 ? "unchanged" : (LastInput() != in0 ? "changed-by-user-input" : "CHANGED-WITHOUT-USER-INPUT")) + "\"}");
        return 0;
    }
}
