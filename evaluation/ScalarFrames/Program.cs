using System.Runtime.CompilerServices;

var value = new Scalar(int.MaxValue - args.Length);
if (value.Scale(3) != unchecked((int.MaxValue - args.Length) * 3))
    throw new Exception("Wrong unchecked result");
if (!value.Capture().Contains(nameof(Scalar.Capture)))
    throw new Exception("Caller missing during capture");
Check<DivideByZeroException>(() => value.Divide(0), nameof(Scalar.Divide));
Check<OverflowException>(() => value.Increase(42), nameof(Scalar.Increase));
Check<OverflowException>(() => value.Narrow(), nameof(Scalar.Narrow));
Check<NullReferenceException>(() => Scalar.Read(null), nameof(Scalar.Read));
Console.WriteLine("Scalar frames passed");

static void Check<T>(Action action, string method) where T : Exception
{
    try { action(); }
    catch (T error)
    {
        if (error.StackTrace?.Contains(method) == true) return;
        throw new Exception("Missing frame for " + method, error);
    }
    throw new Exception("Expected exception from " + method);
}

sealed class Box(int value)
{
    public int Value = value;
}

readonly struct Scalar(int value)
{
    readonly int _value = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Scale(int factor) => unchecked(_value * factor);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Divide(int divisor) => _value / divisor;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Increase(int delta) => checked(_value + delta);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public short Narrow() => checked((short)_value);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Read(Box? box) => box!.Value;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Capture() => Environment.StackTrace;
}
