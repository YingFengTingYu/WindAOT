using System;
using System.Globalization;
using System.Numerics;

public static class IntegerProbe
{
    // The host harness checks the loaded module before calling Main.
    public static Type Implementation() => typeof(BigInteger);

    public static int Main()
    {
        var invariant = CultureInfo.InvariantCulture;
        BigInteger a = BigInteger.Parse("12345678901234567890", invariant);
        BigInteger b = BigInteger.Parse("18446744073709551616", invariant);
        if ((a + b).ToString(invariant) != "30792422974944119506" ||
            (a * 17).ToString(invariant) != "209876541320987654130" ||
            (-a).ToString("N0", invariant) != "-12,345,678,901,234,567,890")
            return 1;

        var little = b.ToByteArray(isUnsigned: true, isBigEndian: false);
        var big = b.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (little.Length != 9 || big.Length != 9 || little[8] != 1 || big[0] != 1 ||
            new BigInteger(little, isUnsigned: true, isBigEndian: false) != b ||
            new BigInteger(big, isUnsigned: true, isBigEndian: true) != b)
            return 2;

        BigInteger wide = BigInteger.Parse("4294967296", invariant);
        try
        {
            nuint n = (nuint)wide;
            if (IntPtr.Size != 8 || (BigInteger)n != wide) return 3;
        }
        catch (OverflowException)
        {
            if (IntPtr.Size != 4) return 4;
        }
        if (!BitConverter.IsLittleEndian || (float)a != 12345678901234567890f) return 5;
        Console.WriteLine(IntPtr.Size);
        Console.WriteLine("integer-ok");
        return 0;
    }
}
