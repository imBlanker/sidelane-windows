// Background scrolling for the Sidelane Windows helper (see SidelaneWin.cs).
//
// Measured in native/win/lab/WheelLab.cs (invisible desktop, Chromium, detector window):
//   IAccessible2 scrollTo / scrollToPoint, UIA ScrollItemPattern  -> scroll, do NOT activate
//   UIA ScrollPattern.Scroll                                      -> scrolls but ACTIVATES the window
//   posted WM_MOUSEWHEEL / WM_MOUSEHWHEEL (incl. touchpad-like small deltas, Ctrl = pinch)
//                                                                 -> dropped by Chromium unless the window is
//                                                                    really under that point (never for a covered,
//                                                                    minimized or ghosted window)
// So scrolling uses IAccessible2 only: "scroll this element into view", "scroll by a page" (bring the
// element a page further to the viewport edge) and "turn a picker column so this item is selected"
// (move the item onto the column's middle row).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Accessibility;

static class IA2
{
    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj); }
    static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
    static readonly Guid IID_IAccessible2 = new Guid("E89F726E-C4F4-4c19-BB19-B647D7FA8478");
    // vtable: IUnknown(3) + IDispatch(4) + IAccessible(21) = 28; IA2: nRelations, relation, relations, role, scrollTo(32), scrollToPoint(33)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ScrollToFn(IntPtr self, int type);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ScrollToPointFn(IntPtr self, int coordType, int x, int y);

    public const int TOP_LEFT = 0, BOTTOM_RIGHT = 1, TOP_EDGE = 2, BOTTOM_EDGE = 3, LEFT_EDGE = 4, RIGHT_EDGE = 5, ANYWHERE = 6;

    static IntPtr Get(IAccessible acc)
    {
        var sp = acc as IServiceProvider;
        if (sp == null) throw new Exception("UNSUPPORTED: this app does not offer background scrolling (no IAccessible2)");
        Guid s = IID_IAccessible, r = IID_IAccessible2; IntPtr p;
        int hr = sp.QueryService(ref s, ref r, out p);
        if (hr != 0 || p == IntPtr.Zero) throw new Exception("UNSUPPORTED: this app does not offer background scrolling (no IAccessible2)");
        return p;
    }

    static T Slot<T>(IntPtr p, int i) where T : class
    {
        return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), i * IntPtr.Size), typeof(T)) as T;
    }

    public static void ScrollTo(IAccessible acc, int type)
    {
        IntPtr p = Get(acc);
        try { Check(Slot<ScrollToFn>(p, 32)(p, type)); } finally { Marshal.Release(p); }
    }

    /// <summary>Move the element's top-left corner to a screen point (scrolling its containers).</summary>
    public static void ScrollToPoint(IAccessible acc, int x, int y)
    {
        IntPtr p = Get(acc);
        try { Check(Slot<ScrollToPointFn>(p, 33)(p, 0 /* IA2_COORDTYPE_SCREEN_RELATIVE */, x, y)); } finally { Marshal.Release(p); }
    }

    static void Check(int hr) { if (hr != 0) throw new Exception("the app refused to scroll (hr=0x" + hr.ToString("X") + ")"); }
}

static class Scrolling
{
    public class Box { public string Ref; public int X, Y, W, H; public string Name; }

    public static int[] Rect(Node n)
    {
        int x = 0, y = 0, w = 0, h = 0;
        try { n.Acc.accLocation(out x, out y, out w, out h, n.Child); } catch { }
        return new[] { x, y, w, h };
    }

    static IAccessible Object(Node n)
    {
        if (n.Child is int && (int)n.Child != 0) throw new Exception("UNSUPPORTED: this element cannot be scrolled to (simple MSAA child)");
        return n.Acc;
    }

    /// <summary>Scroll an element into view: align = top | bottom | left | right | nearest.</summary>
    public static object IntoView(Node n, string align)
    {
        int type = align == "top" ? IA2.TOP_EDGE : align == "bottom" ? IA2.BOTTOM_EDGE : align == "left" ? IA2.LEFT_EDGE :
                   align == "right" ? IA2.RIGHT_EDGE : IA2.ANYWHERE;
        int[] before = Rect(n);
        IA2.ScrollTo(Object(n), type);
        return new Dictionary<string, object> { { "rect", Settle(n, before) } };
    }

    /// <summary>
    /// Turn a picker column (date pickers, picker-view) so that this item sits on the selection row: the
    /// middle of its viewport. The viewport is the nearest ancestor 2.5 - 15 items tall (the visible
    /// window of the column; the content element above the items is much taller).
    /// </summary>
    /// <summary>Chromium updates accessible locations asynchronously: wait until a rect stops changing.</summary>
    public static int[] Settle(Node n, int[] before)
    {
        Thread.Sleep(350);
        int[] last = Rect(n);
        int stable = 0;
        for (int i = 0; i < 20 && stable < 3; i++)
        {
            Thread.Sleep(120);
            int[] now = Rect(n);
            bool same = now[0] == last[0] && now[1] == last[1] && now[2] == last[2] && now[3] == last[3];
            stable = same ? stable + 1 : 0;
            last = now;
        }
        return last;
    }

    /// <summary>The picker's visible column: nearest ancestor 2.5 - 15 items tall (its rect settled).</summary>
    static Node ViewportNode(List<Node> ancestors, int[] r)
    {
        for (int i = ancestors.Count - 1; i >= 0; i--)
        {
            int[] a = Rect(ancestors[i]);
            if (a[3] >= r[3] * 2.5 && a[3] <= r[3] * 15 && a[2] >= r[2] * 0.5) return ancestors[i];
        }
        return null;
    }

    /// <summary>
    /// Turn a picker column (date pickers, picker-view) so that this item sits on the selection row: the
    /// middle of its viewport (the nearest ancestor 2.5 - 15 items tall; the content element above the
    /// items is much taller). Bring it into view first (so outer containers do not absorb part of the
    /// move), then align it, then correct once if the column snapped to a neighbour.
    /// </summary>
    public static object Pick(Node item, List<Node> ancestors)
    {
        int[] r0 = Rect(item);
        var vpNode = ViewportNode(ancestors, r0);
        if (vpNode == null) throw new Exception("no picker column found around this item (is it a scroll-wheel picker?)");
        int[] vp0 = Rect(vpNode);
        IA2.ScrollTo(Object(item), IA2.ANYWHERE);
        int[] r = Settle(item, r0);
        int[] vp = Settle(vpNode, vp0);
        if (r[3] <= 0) throw new Exception("the item has no size");
        int off = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int center = vp[1] + vp[3] / 2;
            off = (r[1] + r[3] / 2) - center;
            if (attempt > 0 && Math.Abs(off) <= Math.Max(2, r[3] / 2)) break;
            IA2.ScrollToPoint(Object(item), r[0], r[1] - off);
            int[] before = r, vpBefore = vp;
            r = Settle(item, before);
            vp = Settle(vpNode, vpBefore);
            off = (r[1] + r[3] / 2) - (vp[1] + vp[3] / 2);
            if (Math.Abs(off) <= Math.Max(2, r[3] / 2)) break;
        }
        // Final check after everything settled (snapping, outer containers): correct once more if needed.
        Thread.Sleep(400);
        r = Settle(item, r); vp = Settle(vpNode, vp);
        off = (r[1] + r[3] / 2) - (vp[1] + vp[3] / 2);
        if (Math.Abs(off) > Math.Max(2, r[3] / 2)) { IA2.ScrollToPoint(Object(item), r[0], r[1] - off); r = Settle(item, r); vp = Settle(vpNode, vp); off = (r[1] + r[3] / 2) - (vp[1] + vp[3] / 2); }
        return new Dictionary<string, object> {
            { "centered", Math.Abs(off) <= Math.Max(2, r[3] / 2) }, { "offsetPx", off }, { "viewport", vp }, { "rect", r } };
    }

    /// <summary>
    /// Scroll `container` (or the page) by about `pages` viewports: take a visible element as shallow as
    /// possible under the container (so it is not inside a nested scroller) and move it by that distance
    /// with scrollToPoint; only the scroll area that contains it moves.
    /// </summary>
    public static object By(Node container, List<Box> boxes, string direction, double pages, Func<string, Node> resolve, int baseDepth)
    {
        int[] vp = Rect(container);
        if (vp[2] <= 0 || vp[3] <= 0) throw new Exception("the scroll area has no size");
        bool vertical = direction == "up" || direction == "down";
        bool forward = direction == "down" || direction == "right";
        int size = vertical ? vp[3] : vp[2];
        int delta = (int)(pages * size * 0.85);
        Box best = null; int bestDepth = int.MaxValue;
        foreach (var b in boxes)
        {
            if (b.Ref.Length == 0 || b.W <= 0 || b.H <= 0) continue;
            int len = vertical ? b.H : b.W;
            if (len >= size) continue;
            bool visible = b.X < vp[0] + vp[2] && b.X + b.W > vp[0] && b.Y < vp[1] + vp[3] && b.Y + b.H > vp[1];
            if (!visible) continue;
            int depth = b.Ref.Split('.').Length - baseDepth;
            if (depth <= 0) continue;
            if (depth < bestDepth || (depth == bestDepth && (vertical ? b.Y < best.Y : b.X < best.X))) { best = b; bestDepth = depth; }
        }
        if (best == null) return new Dictionary<string, object> { { "moved", false }, { "reason", "nothing visible to scroll by" } };
        var node = resolve(best.Ref);
        int[] before = Rect(node);
        int nx = vertical ? before[0] : before[0] + (forward ? -delta : delta);
        int ny = vertical ? before[1] + (forward ? -delta : delta) : before[1];
        IA2.ScrollToPoint(Object(node), nx, ny);
        int[] after = Settle(node, before);
        int moved = vertical ? before[1] - after[1] : before[0] - after[0];
        return new Dictionary<string, object> {
            { "moved", moved != 0 }, { "pixels", moved }, { "anchor", best.Name ?? "" },
            { "reason", moved == 0 ? (forward ? "already at the end" : "already at the start") : null } };
    }

}
