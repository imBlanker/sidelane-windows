// User-facing windows of the Sidelane Windows helper: the per-app consent prompt and the live previews
// of windows kept working invisibly (see SidelaneWin.cs, Ghosts.cs).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

/// <summary>
/// Base of every Sidelane window: it NEVER takes focus (WS_EX_NOACTIVATE, MA_NOACTIVATE, no focusable
/// controls - buttons are labels), stays on top, has no taskbar button and is excluded from screen
/// capture, so neither agent screenshots nor screen recordings show it. Agents cannot operate it either:
/// windows of this process are never listed or bindable.
/// </summary>
class QuietForm : Form
{
    public static readonly float S = Dpi();
    public static readonly bool Zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235), Line = Color.FromArgb(203, 213, 225), Muted = Color.FromArgb(100, 116, 139);
    static readonly List<QuietForm> Stack = new List<QuietForm>();

    static float Dpi() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return Math.Max(1f, g.DpiX / 96f); }
    public static int P(float px) { return (int)Math.Round(px * S); }

    public QuietForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        Font = new Font(Zh ? "Microsoft YaHei UI" : "Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        Location = new Point(-32000, -32000);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x80 /* WS_EX_TOOLWINDOW */ | 0x8 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21 /* WM_MOUSEACTIVATE */) { m.Result = new IntPtr(3 /* MA_NOACTIVATE */); return; }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win.ExcludeFromCapture(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var pen = new Pen(Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    public void ShowQuietly() { Stack.Add(this); Arrange(); Show(); }

    protected override void OnFormClosed(FormClosedEventArgs e) { Stack.Remove(this); Arrange(); base.OnFormClosed(e); }

    /// <summary>A column in the bottom-right corner of the primary screen's work area, oldest at the bottom.</summary>
    static void Arrange()
    {
        var wa = Screen.PrimaryScreen.WorkingArea;
        int y = wa.Bottom - P(12);
        foreach (var f in Stack)
        {
            y -= f.Height;
            f.Location = new Point(wa.Right - P(12) - f.Width, y);
            y -= P(8);
        }
    }

    public static Label Lbl(string s, Font font, Color color, int width)
    {
        return new Label { Text = s, Font = font, ForeColor = color, AutoSize = true, MaximumSize = new Size(width, 0), BackColor = Color.Transparent, UseMnemonic = false };
    }
}

/// <summary>A click target that can never take focus (a Label is not selectable).</summary>
class FlatButton : Label
{
    readonly Color normal, hover;
    public FlatButton(string text, bool primary, int width, int height)
    {
        Text = text; AutoSize = false; Size = new Size(width, height); TextAlign = ContentAlignment.MiddleCenter; Cursor = Cursors.Hand;
        UseMnemonic = false;
        normal = primary ? QuietForm.Accent : Color.FromArgb(241, 245, 249);
        hover = primary ? Color.FromArgb(29, 78, 216) : Color.FromArgb(226, 232, 240);
        BackColor = normal; ForeColor = primary ? Color.White : Color.FromArgb(15, 23, 42);
    }
    protected override void OnMouseEnter(EventArgs e) { BackColor = hover; base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { BackColor = normal; base.OnMouseLeave(e); }
}

/// <summary>
/// "May the agent operate this app?" Asked once per app and agent session (or remembered), answered only
/// by a person: no window of ours can be bound or clicked by an agent. Unanswered = refused, nothing saved.
/// </summary>
class ConsentPrompt : QuietForm
{
    readonly object id;
    readonly FlatButton deny;
    readonly Timer timer;
    int left;
    bool remember, answered;

    public static void Ask(object id, string app, string exePath, string title, string reason, int timeoutMs, string destination = null)
    {
        Ui.Post(() => new ConsentPrompt(id, app, exePath, title, reason, timeoutMs, destination).ShowQuietly());
    }

    ConsentPrompt(object id, string app, string exePath, string title, string reason, int timeoutMs, string destination)
    {
        this.id = id;
        bool remote = !string.IsNullOrEmpty(destination);
        left = Math.Max(5, timeoutMs / 1000);
        int w = P(400), pad = P(16), inner = w - 2 * pad;
        var bold = new Font(Font, FontStyle.Bold);
        var small = new Font(Font.FontFamily, 11f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        int y = pad;
        Func<Control, Control> add = c => { c.Location = new Point(pad, y); Controls.Add(c); y += c.PreferredSize.Height + P(6); return c; };
        add(Lbl(Zh ? "Sidelane：允许 Agent 操作这个应用吗？" : "Sidelane: allow the agent to operate this app?", bold, Color.FromArgb(15, 23, 42), inner));
        if (remote) add(Lbl((Zh ? "远程主机 (SSH)：" : "Remote host (SSH): ") + destination, bold, Accent, inner));
        string body = (Zh ? "应用：" : "App: ") + app + "\n" + (Zh ? "窗口：" : "Window: ") + title;
        if (!string.IsNullOrEmpty(reason)) body += "\n" + (Zh ? "Agent 声明的用途：" : "Agent's stated purpose: ") + reason;
        add(Lbl(body, Font, Color.FromArgb(30, 41, 59), inner));
        add(Lbl(exePath, small, Muted, inner));
        string scope = Zh ? "允许后，Agent 会在后台读取并操作这个应用的窗口。表单最终提交、付款、密码仍须你本人完成。"
            : "The agent can read and operate this app's windows in the background. Final form submission, payments and passwords stay with you.";
        if (!remote) scope += Zh ? "撤销：sidelane consent revoke" : " Revoke: sidelane consent revoke";
        add(Lbl(scope, small, Muted, inner));
        if (remote)
        {
            add(Lbl(Zh ? "仅本次 Agent 会话，适用于此程序的所有窗口，不限于上述用途。不保存授权。"
                : "This agent session only. Covers all windows of this executable, not just the stated purpose. Not saved.", bold, Accent, inner));
        }
        else
        {
            var check = new FlatButton("", false, inner, P(26)) { TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White };
            Action paintCheck = () => check.Text = (remember ? "☑ " : "☐ ") + (Zh ? "记住我的选择（以后不再询问）" : "Remember my choice for this app");
            paintCheck();
            check.Click += (s, e) => { remember = !remember; paintCheck(); };
            add(check);
        }
        y += P(4);
        int bw = P(96), bh = P(30);
        var allow = new FlatButton(remote ? (Zh ? "本次允许" : "Allow once") : (Zh ? "允许" : "Allow"), true, bw, bh) { Location = new Point(w - pad - bw, y) };
        deny = new FlatButton("", false, bw, bh) { Location = new Point(w - pad - 2 * bw - P(8), y) };
        allow.Click += (s, e) => Answer(remember ? "allow-always" : "allow-once");
        deny.Click += (s, e) => Answer(remember ? "deny-always" : "deny-once");
        Controls.Add(allow); Controls.Add(deny);
        ClientSize = new Size(w, y + bh + pad);
        if (remote && (Height + P(24) > Screen.PrimaryScreen.WorkingArea.Height || Width + P(24) > Screen.PrimaryScreen.WorkingArea.Width))
        {
            Out.Reply(id, new Dictionary<string, object> { { "decision", "deny-once" } });
            Dispose();
            throw new InvalidOperationException("Consent prompt does not fit the screen");
        }
        PaintDeny();
        timer = new Timer { Interval = 1000 };
        timer.Tick += (s, e) => { if (--left <= 0) Answer("timeout"); else PaintDeny(); };
        timer.Start();
    }

    void PaintDeny() { deny.Text = (Zh ? "拒绝" : "Deny") + " (" + left + ")"; }

    void Answer(string decision)
    {
        if (answered) return;
        answered = true;
        timer.Stop();
        Out.Reply(id, new Dictionary<string, object> { { "decision", decision } });
        Close();
        Dispose();
    }
}

/// <summary>
/// Live preview of the windows the agent is keeping working invisibly, so the user can watch (and
/// stop) background work. "Show" gives the window back to the user at once (the agent then pauses);
/// "x" hides the preview. Repainted twice a second from PrintWindow, only while the window is ghosted.
/// </summary>
static class Previews
{
    static bool enabled = true;
    static readonly Dictionary<long, PreviewWindow> Open_ = new Dictionary<long, PreviewWindow>();
    static readonly HashSet<long> Dismissed = new HashSet<long>();

    public static void Configure(bool on)
    {
        enabled = on;
        if (!on) Ui.Post(() => { foreach (var f in new List<PreviewWindow>(Open_.Values)) f.Close(); Open_.Clear(); });
    }

    public static void Open(IntPtr h, string title)
    {
        long k = h.ToInt64();
        if (!enabled) return;
        Ui.Post(() =>
        {
            if (!enabled || Dismissed.Contains(k) || Open_.ContainsKey(k)) return;
            var f = new PreviewWindow(k, title);
            Open_[k] = f;
            f.FormClosed += (s, e) => Open_.Remove(k);
            f.ShowQuietly();
        });
    }

    public static void Close(long k)
    {
        Ui.Post(() => { PreviewWindow f; if (Open_.TryGetValue(k, out f)) { Open_.Remove(k); f.Close(); f.Dispose(); } });
    }

    public static void Dismiss(long k) { Dismissed.Add(k); Close(k); }
}

class PreviewWindow : QuietForm
{
    readonly long hwnd;
    readonly Timer timer;
    readonly Rectangle view;
    Bitmap frame;

    public PreviewWindow(long hwnd, string title)
    {
        this.hwnd = hwnd;
        Win.RECT r; Win.GetWindowRect(new IntPtr(hwnd), out r);
        int tw = Math.Max(1, r.Right - r.Left), th = Math.Max(1, r.Bottom - r.Top);
        int w = P(320), head = P(30);
        int vh = Math.Min(P(240), Math.Max(P(80), (int)((long)w * th / tw)));
        view = new Rectangle(1, head, w - 2, vh);
        ClientSize = new Size(w, head + vh + 1);
        var label = Lbl((Zh ? "Agent 后台操作中：" : "Agent working in: ") + title, Font, Color.FromArgb(15, 23, 42), w - P(120));
        label.AutoEllipsis = true; label.AutoSize = false; label.Size = new Size(w - P(124), head - P(4)); label.TextAlign = ContentAlignment.MiddleLeft;
        label.Location = new Point(P(8), P(2));
        var show = new FlatButton(Zh ? "显示" : "Show", true, P(56), P(22)) { Location = new Point(w - P(96), P(4)) };
        var hide = new FlatButton("×", false, P(28), P(22)) { Location = new Point(w - P(36), P(4)) };
        show.Click += (s, e) => Ghosts.UserTakeover(hwnd);
        hide.Click += (s, e) => Previews.Dismiss(hwnd);
        Controls.Add(label); Controls.Add(show); Controls.Add(hide);
        DoubleBuffered = true;
        timer = new Timer { Interval = 500 };
        timer.Tick += (s, e) => Grab();
        timer.Start();
        Grab();
    }

    void Grab()
    {
        var h = new IntPtr(hwnd);
        if (!Win.IsWindow(h)) { Close(); return; }
        if (Win.IsIconic(h)) return;
        Win.RECT r; Win.GetWindowRect(h, out r);
        int w = r.Right - r.Left, ht = r.Bottom - r.Top;
        if (w <= 0 || ht <= 0) return;
        var bmp = new Bitmap(w, ht);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr dc = g.GetHdc();
            bool ok = Win.PrintWindow(h, dc, 2 /* PW_RENDERFULLCONTENT */);
            g.ReleaseHdc(dc);
            if (!ok) { bmp.Dispose(); return; }
        }
        var old = frame; frame = bmp; if (old != null) old.Dispose();
        Invalidate(view);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (frame == null) return;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        float k = Math.Min((float)view.Width / frame.Width, (float)view.Height / frame.Height);
        int dw = (int)(frame.Width * k), dh = (int)(frame.Height * k);
        e.Graphics.DrawImage(frame, new Rectangle(view.X + (view.Width - dw) / 2, view.Y + (view.Height - dh) / 2, dw, dh));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        if (frame != null) { frame.Dispose(); frame = null; }
        base.OnFormClosed(e);
    }
}
