// UI thread and user-activity monitor for the Sidelane Windows helper (see SidelaneWin.cs).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// One STA thread with a message loop for everything that needs window messages: raw input, the
/// consent prompt and the ghost previews. The request loop never blocks on it.
/// </summary>
static class Ui
{
    static SynchronizationContext ctx;

    public static void Start(bool monitor = true)
    {
        var ready = new ManualResetEvent(false);
        var t = new Thread(() =>
        {
            ctx = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(ctx);
            if (monitor) try { Activity.Start(); } catch { /* reads and actions keep working without activity data */ }
            ready.Set();
            Application.Run();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        ready.WaitOne();
    }

    public static void Post(Action a) { ctx.Post(_ => { try { a(); } catch { } }, null); }

    public static T Send<T>(Func<T> f)
    {
        T result = default(T);
        Exception error = null;
        ctx.Send(_ => { try { result = f(); } catch (Exception e) { error = e; } }, null);
        if (error != null) throw error;
        return result;
    }
}

/// <summary>
/// Who touched which window, from raw input (RIDEV_INPUTSINK: seen even while we are in the background).
/// Only key presses, mouse button presses and wheel turns count - not mere pointer movement.
/// Source: a physical device (hDevice != 0, or pen/touch) is the USER; input injected by software
/// (SendInput, hDevice == 0) is ANOTHER PROGRAM - DeepSeek Harness tags its input, so it is named.
/// Sidelane itself never injects input, so nothing here is ever ours.
/// Attribution: keyboard -> the foreground window; mouse -> the top-level window under the pointer
/// (a ghosted window is click-through, so clicks pass through it and never count for it).
/// </summary>
static class Activity
{
    class Rec { public long UserAt; public long ProgramAt; public string Program; }

    const uint RID_INPUT = 0x10000003, RIDEV_INPUTSINK = 0x100, WM_INPUT = 0x00FF;
    const uint DSH_TAG = 0x44534843; // "DSHC": DeepSeek Harness computer use marks its SendInput this way
    static readonly object Lock = new object();
    static readonly Dictionary<long, Rec> ByWindow = new Dictionary<long, Rec>();
    static long lastUser;
    static Sink sink;
    public static bool Available { get; private set; }

    sealed class Sink : NativeWindow
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT) { try { OnInput(m.LParam); } catch { } }
            base.WndProc(ref m);
        }
    }

    public static void Start()
    {
        sink = new Sink();
        sink.CreateHandle(new CreateParams { Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
        var devices = new[] {
            new Win.RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = RIDEV_INPUTSINK, Target = sink.Handle }, // mouse
            new Win.RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = RIDEV_INPUTSINK, Target = sink.Handle }, // keyboard
        };
        Available = Win.RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf(typeof(Win.RAWINPUTDEVICE)));
    }

    static void OnInput(IntPtr lParam)
    {
        uint header = (uint)(IntPtr.Size == 8 ? 24 : 16), size = 0;
        Win.GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, header);
        if (size == 0 || size > 4096) return;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Win.GetRawInputData(lParam, RID_INPUT, buf, ref size, header) == uint.MaxValue) return;
            int type = Marshal.ReadInt32(buf, 0);
            IntPtr device = Marshal.ReadIntPtr(buf, 8);
            int o = (int)header;
            uint extra;
            IntPtr target;
            if (type == 0) // mouse: count presses and wheel only
            {
                ushort buttons = (ushort)Marshal.ReadInt16(buf, o + 4);
                if ((buttons & (0x0001 | 0x0004 | 0x0010 | 0x0040 | 0x0100 | 0x0400 | 0x0800)) == 0) return;
                extra = (uint)Marshal.ReadInt32(buf, o + 20);
                Win.POINT p; Win.GetCursorPos(out p);
                target = Win.GetAncestor(Win.WindowFromPoint(p), 2);
            }
            else if (type == 1) // keyboard: key presses only
            {
                ushort flags = (ushort)Marshal.ReadInt16(buf, o + 2);
                if ((flags & 1) != 0) return; // RI_KEY_BREAK
                extra = (uint)Marshal.ReadInt32(buf, o + 12);
                target = Win.GetAncestor(Win.GetForegroundWindow(), 2);
            }
            else return;
            Record(target.ToInt64(), Classify(device, extra), Win.Now());
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    static string Classify(IntPtr device, uint extra)
    {
        if (device != IntPtr.Zero) return null; // the user (a physical keyboard / mouse)
        if ((extra & 0xFFFFFF00) == 0xFF515700) return null; // the user (pen / touch)
        if (extra == DSH_TAG) return "DeepSeek Harness computer use";
        return "another program";
    }

    static void Record(long hwnd, string program, long now)
    {
        lock (Lock)
        {
            if (program == null) lastUser = now;
            if (hwnd == 0) return;
            Rec r;
            if (!ByWindow.TryGetValue(hwnd, out r))
            {
                if (ByWindow.Count >= 512) Prune(now);
                ByWindow[hwnd] = r = new Rec();
            }
            if (program == null) r.UserAt = now;
            else { r.ProgramAt = now; r.Program = program; }
        }
    }

    static void Prune(long now)
    {
        var old = new List<long>();
        foreach (var kv in ByWindow) if (now - Math.Max(kv.Value.UserAt, kv.Value.ProgramAt) > 600000) old.Add(kv.Key);
        foreach (var k in old) ByWindow.Remove(k);
        if (ByWindow.Count >= 512) ByWindow.Clear();
    }

    /// <summary>For each window: how long ago the user / another program last pressed a key, a button or the wheel in it.</summary>
    public static Dictionary<string, object> Query(IEnumerable<long> hwnds)
    {
        long now = Win.Now();
        var windows = new Dictionary<string, object>();
        object idle;
        lock (Lock)
        {
            foreach (var h in hwnds)
            {
                Rec r;
                ByWindow.TryGetValue(h, out r);
                windows[h.ToString()] = new Dictionary<string, object> {
                    { "userMsAgo", r != null && r.UserAt > 0 ? (object)(now - r.UserAt) : null },
                    { "programMsAgo", r != null && r.ProgramAt > 0 ? (object)(now - r.ProgramAt) : null },
                    { "program", r != null ? r.Program : null },
                };
            }
            idle = lastUser > 0 ? (object)(now - lastUser) : null; // unknown until the user's first key / button since start
        }
        return new Dictionary<string, object> { { "available", Available }, { "userIdleMs", idle }, { "windows", windows } };
    }
}
