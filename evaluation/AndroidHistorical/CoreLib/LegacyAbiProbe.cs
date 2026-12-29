using System;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.Arm;
using System.Threading;

public static class LegacyAbiProbe
{
    private static long _wide;

    public static int Main()
    {
        int arch = (int)RuntimeInformation.ProcessArchitecture;
        int pointerSize = IntPtr.Size;
        int uintptrSize = UIntPtr.Size;
        bool le = BitConverter.IsLittleEndian;
        // Evaluate the four intrinsic queries before any early return.
        bool arm = ArmBase.IsSupported;
        bool advSimd = AdvSimd.IsSupported;
        bool a64 = ArmBase.Arm64.IsSupported;
        bool simd64 = AdvSimd.Arm64.IsSupported;
        Console.WriteLine(arch);
        Console.WriteLine(pointerSize);
        Console.WriteLine(uintptrSize);
        Console.WriteLine(le);
        Console.WriteLine(arm);
        Console.WriteLine(advSimd);
        Console.WriteLine(a64);
        Console.WriteLine(simd64);
        if (arch != 100 && arch != 101 && arch != 102) return 11;
        if (pointerSize != (arch == 102 ? 8 : 4) || pointerSize != uintptrSize) return 12;
        if (!le || arm || advSimd || a64 || simd64) return 13;
        const long initial = 0x1234567812345678L;
        const long changed = 0x0234567802345678L;
        Volatile.Write(ref _wide, initial);
        if (Interlocked.CompareExchange(ref _wide, changed, initial) != initial) return 14;
        if (Volatile.Read(ref _wide) != changed) return 15;
        Console.WriteLine("legacy-abi-ok");
        return 0;
    }
}
