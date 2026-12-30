using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Intentionally no UnmanagedFunctionPointer, generic Marshal overload, or
// reverse conversion. Any one of those can change AOT stub availability.
internal static unsafe class Program
{
    private delegate nint Callback(nint env, nint self, nint value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Delegate Load() => new Callback(Add);

    private static nint Add(nint env, nint self, nint value) => env + self + value;

    public static void Main()
    {
        var callback = Load();
        nint address;
        try { address = Marshal.GetFunctionPointerForDelegate(callback); }
        catch (Exception ex)
        {
            Console.WriteLine("plain=" + ex.GetType().Name);
            return;
        }
        var invoke = (delegate* unmanaged<nint, nint, nint, nint>)address;
        GC.Collect();
        if (invoke(10, 20, 12) != 42) throw new InvalidOperationException();
        Console.WriteLine("plain=ok");
        GC.KeepAlive(callback);
    }
}
