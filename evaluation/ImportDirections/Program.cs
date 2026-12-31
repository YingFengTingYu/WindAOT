using System.Runtime.InteropServices;
using System.Text;

internal static class Program
{
    [DllImport("DirectionInterop", EntryPoint = "EditWide", CharSet = CharSet.Unicode)]
    private static extern int Inspect([In] StringBuilder value);

    [DllImport("DirectionInterop", CharSet = CharSet.Unicode)]
    private static extern int EditWide(StringBuilder value);

    [DllImport("DirectionInterop", EntryPoint = "EditNarrow", CharSet = CharSet.Ansi)]
    private static extern int InspectAnsi([In] StringBuilder value);

    [DllImport("DirectionInterop", CharSet = CharSet.Ansi)]
    private static extern int EditNarrow([In, Out] StringBuilder value);

    [DllImport("DirectionInterop", CharSet = CharSet.Unicode)]
    private static extern void FillWide([Out] StringBuilder value);

    [DllImport("DirectionInterop", CharSet = CharSet.Ansi)]
    private static extern void FillNarrow([Out] StringBuilder value);

    [DllImport("DirectionInterop")]
    private static extern void Dirty(int code);

    [DllImport("DirectionInterop", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int Exchange(int code);

    [DllImport("DirectionInterop")]
    private static extern nint Address();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, SetLastError = true)]
    private delegate int Capture(int code);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Ignore(int code);

    private static int Main()
    {
        var wide = new StringBuilder("small", 16);
        Check(Inspect(wide) == 1 && wide.ToString() == "small");
        Check(EditWide(wide) == 1 && wide.ToString() == "Small");
        FillWide(wide);
        Check(wide.ToString() == "abc");
        var narrow = new StringBuilder("small", 16);
        Check(InspectAnsi(narrow) == 1 && narrow.ToString() == "small");
        Check(EditNarrow(narrow) == 1 && narrow.ToString() == "Small");
        FillNarrow(narrow);
        Check(narrow.ToString() == "xyz");

        nint address = Address();
        var capture = Marshal.GetDelegateForFunctionPointer<Capture>(address);
        var ignore = Marshal.GetDelegateForFunctionPointer<Ignore>(address);
        // Warm the import, then leave a nonzero platform error immediately
        // before each transition. Only opted-in calls update the managed slot.
        Exchange(0);
        Dirty(11);
        int previous = Exchange(35);
        int saved = Marshal.GetLastPInvokeError();
        Check(previous == 0 && saved == 35);
        Dirty(29);
        previous = capture(41);
        saved = Marshal.GetLastPInvokeError();
        Check(previous == 0 && saved == 41);
        Marshal.SetLastPInvokeError(86);
        ignore(19);
        Check(Marshal.GetLastPInvokeError() == 86);
        return 100;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Native import mismatch");
        Console.WriteLine("PASS");
    }
}
