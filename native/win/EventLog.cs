// Event log of the Sidelane Windows helper (see SidelaneWin.cs): what the agent did to which window,
// ghost mode on/off, takeovers, and foreground switches - so that a problem the user notices (e.g. a
// missing input-method candidate window) can be matched with what Sidelane was doing at that moment.
// Privacy: no keystrokes, no text values; foreground switches record process and window class only,
// titles only for windows Sidelane operates. ~/.sidelane/helper-events.log, rotated at 1 MB.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

static class EventLog
{
    static readonly object Lock = new object();
    static string path;
    static Timer fgTimer;
    static IntPtr lastFg = IntPtr.Zero;
    static readonly HashSet<long> Operated = new HashSet<long>();

    public static void Init(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            path = Path.Combine(dir, "helper-events.log");
            Write("helper start pid=" + System.Diagnostics.Process.GetCurrentProcess().Id);
            fgTimer = new Timer(_ => Foreground(), null, 500, 500);
        }
        catch { path = null; }
    }

    public static void Write(string line)
    {
        if (path == null) return;
        lock (Lock)
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 1000000) { string old = path + ".old"; if (File.Exists(old)) File.Delete(old); File.Move(path, old); }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    /// <summary>Remember a window the agent operates (its title may then be logged).</summary>
    public static string Window(IntPtr h)
    {
        lock (Lock) Operated.Add(h.ToInt64());
        uint pid; Win.GetWindowThreadProcessId(h, out pid);
        return "hwnd=" + h.ToInt64() + " '" + Win.Text(h) + "' (" + Path.GetFileName(Win.Exe(pid)) + ")";
    }

    static void Foreground()
    {
        IntPtr fg = Win.GetForegroundWindow();
        if (fg == lastFg) return;
        lastFg = fg;
        IntPtr root = Win.GetAncestor(fg, 2);
        uint pid; Win.GetWindowThreadProcessId(fg, out pid);
        bool operated; lock (Lock) operated = Operated.Contains(root.ToInt64());
        Write("foreground -> " + Path.GetFileName(Win.Exe(pid)) + " [" + Win.Cls(fg) + "]" + (operated ? " = operated window '" + Win.Text(root) + "'" : "") +
              (Ghosts.IsGhosted(root) ? " (GHOSTED)" : ""));
    }
}
