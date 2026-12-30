using System;
using System.Runtime.InteropServices;
using System.Threading;

internal static class RiscV64AbiProbe
{
    private static long _value;

    public static int Main()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.RiscV64) return 11;
        if (IntPtr.Size != 8 || UIntPtr.Size != 8 || !BitConverter.IsLittleEndian) return 12;
        const long initial = 0x1234567812345678L;
        Volatile.Write(ref _value, initial);
        if (Interlocked.CompareExchange(ref _value, -1, initial) != initial || Volatile.Read(ref _value) != -1)
            return 13;
        Console.WriteLine("riscv64-abi-ok");
        return 0;
    }
}
