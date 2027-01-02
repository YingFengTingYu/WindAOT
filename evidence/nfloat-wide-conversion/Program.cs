using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
class Program {
    static void Check<T>(T value) where T : INumberBase<T> {
        var a=NFloat.CreateChecked(value); var b=NFloat.CreateSaturating(value); var c=NFloat.CreateTruncating(value);
        Console.WriteLine($"{typeof(T).Name}: {BitConverter.DoubleToInt64Bits((double)a):X16},{BitConverter.DoubleToInt64Bits((double)b):X16},{BitConverter.DoubleToInt64Bits((double)c):X16}");
    }
    static void Main(){
        Console.WriteLine($"size: {NFloat.Size}");
        Check(3.141592653589793); Check(-0.0); Check(double.PositiveInfinity); Check(double.NaN);
        Check(1.5f); Check(float.NegativeInfinity); Check(-17); Check(ulong.MaxValue); Check((nint)(-123)); Check((nuint)42);
        Check((byte)255); Check((char)65535); Check(short.MinValue); Check(uint.MaxValue); Check(long.MinValue);
        var random = new Random(42); for(int i=0;i<5;i++){var x=random.NextBinaryFloat<NFloat>(); Console.WriteLine($"random: {BitConverter.DoubleToInt64Bits((double)x):X16}");}
    }
}
