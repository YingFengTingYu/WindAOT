using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Microsoft.VisualBasic;

internal static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern ErrObject NewError();

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureException")]
    private static extern void Capture(ErrObject target, Exception cause);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureException")]
    private static extern void Capture(ErrObject target, Exception cause, int number);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern DateTime ReadTime(SerializationInfo info, StreamingContext context);

    private static void Errors()
    {
        var error = NewError();
        var first = new InvalidOperationException("one");
        Capture(error, first);
        Console.WriteLine(ReferenceEquals(error.GetException(), first));
        var second = new ArgumentException("two");
        Capture(error, second, 3);
        Console.WriteLine(ReferenceEquals(error.GetException(), second));
    }

    private static void Time()
    {
        var f = new FormatterConverter();
        var ticks = new SerializationInfo(typeof(DateTime), f);
        ticks.AddValue("ticks", 123456L);
        var date = ReadTime(ticks, default);
        Console.WriteLine(date.Ticks);
        Console.WriteLine((int)date.Kind);
        var flags = new SerializationInfo(typeof(DateTime), f);
        flags.AddValue("ticks", 12L);
        flags.AddValue("dateData", (3UL << 62) | 7654321UL);
        date = ReadTime(flags, default);
        Console.WriteLine(date.Ticks);
        Console.WriteLine((int)date.Kind);
        try { ReadTime(new SerializationInfo(typeof(DateTime), f), default); }
        catch (SerializationException) { Console.WriteLine("missing"); }
        var invalid = new SerializationInfo(typeof(DateTime), f);
        invalid.AddValue("dateData", (ulong)DateTime.MaxValue.Ticks + 1UL);
        try { ReadTime(invalid, default); }
        catch (SerializationException) { Console.WriteLine("outside"); }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Errors();
        Time();
    }
}
