using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

static class ConcurrentEntry
{
    [ThreadStatic] static int calls;
    static object empty;

    [UnmanagedCallersOnly(EntryPoint = "CheckThread")]
    public static int CheckThread()
    {
        // Register each foreign thread before the driver opens the barrier.
        if (++calls == 1) return 1;
        if (calls != 2) return -1;

        // These first uses construct shared runtime objects. A thread seeing
        // an incomplete initializer may read a null source or a second pool.
        var token = new CancellationToken(true);
        if (!token.IsCancellationRequested || !token.CanBeCanceled) return -2;
        var array = Array.Empty<byte>();
        object previous = Interlocked.CompareExchange(ref empty, array, null);
        if (previous != null && previous != array) return -3;
        if (CultureInfo.InvariantCulture.Name != string.Empty ||
            (-12).ToString(CultureInfo.InvariantCulture) != "-12") return -4;
        // On XP the first name lookup builds the LCID table. On later
        // systems the same binary can use the resolved locale entry point.
        if (CultureInfo.GetCultureInfo("en-US").Name != "en-US") return -6;
        return 100;
    }
}
