// Read-only: dump the MSAA tree of a window (role, name, value, default action, state).
// Never calls any action. Verifies the foreground window did not change.
// Usage: MsaaDump.exe <hwnd> [maxNodes]
using System;
using System.Runtime.InteropServices;
using Accessibility;

static class MsaaDump
{
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible acc);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible parent, int start, int count, [Out] object[] children, out int obtained);
    [DllImport("oleacc.dll", CharSet = CharSet.Unicode)] static extern uint GetRoleText(uint role, System.Text.StringBuilder s, uint n);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    static int count, max;

    static string S(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }

    static void Walk(IAccessible acc, int depth)
    {
        if (count >= max || depth > 60) return;
        int n = 0;
        try { n = acc.accChildCount; } catch { }
        if (n <= 0) return;
        var kids = new object[n];
        int got;
        if (AccessibleChildren(acc, 0, n, kids, out got) != 0) return;
        for (int i = 0; i < got && count < max; i++)
        {
            IAccessible a = kids[i] as IAccessible;
            object child = 0;
            if (a == null) { a = acc; child = kids[i]; }
            string name = S(() => a.get_accName(child)).Replace("\n", " ");
            string da = S(() => a.get_accDefaultAction(child));
            string val = S(() => a.get_accValue(child));
            uint role = 0; try { role = Convert.ToUInt32(a.get_accRole(child)); } catch { }
            var rs = new System.Text.StringBuilder(64); GetRoleText(role, rs, 64);
            if (name.Length > 0 || da.Length > 0 || val.Length > 0)
            {
                Console.WriteLine(new string(' ', Math.Min(depth, 20)) + rs + " | " + (name.Length > 40 ? name.Substring(0, 40) : name) +
                    (val.Length > 0 ? " | value=" + val : "") + (da.Length > 0 ? " | DEFAULT=" + da : ""));
                count++;
            }
            if (kids[i] is IAccessible) Walk(a, depth + 1);
        }
    }

    static int Main(string[] args)
    {
        IntPtr hwnd = new IntPtr(long.Parse(args[0]));
        max = args.Length > 1 ? int.Parse(args[1]) : 200;
        IntPtr fg0 = GetForegroundWindow();
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        IAccessible root;
        if (AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, ref iid, out root) != 0 || root == null) { Console.WriteLine("no IAccessible"); return 1; }
        Walk(root, 0);
        Console.WriteLine("-- nodes printed: " + count + ", foreground unchanged: " + (GetForegroundWindow() == fg0));
        return 0;
    }
}
