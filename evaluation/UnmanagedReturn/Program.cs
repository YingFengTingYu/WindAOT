using System.Globalization;
using System.Runtime.InteropServices;

// A diagnostic fixture only. Static analysis must fail before a DLL is loaded.
internal static class Program
{
    [DllImport("windaot_unavailable", ExactSpelling = true)]
    private static extern object GetObject();

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        System.GC.KeepAlive(GetObject());
    }
}
