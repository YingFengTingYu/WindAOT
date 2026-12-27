using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal enum Tiny : byte { High = 246 }
internal enum Wide : ulong { Edge = ulong.MaxValue }
internal static class Program
{
    public static void Values(int required, int count = -17, bool enabled = true, string text = "written",
        object? explicitNull = null, Tiny small = Tiny.High, Wide large = Wide.Edge, decimal cost = 34.21m) { }
    public static void Tags([Optional] object marker, [Optional, DateTimeConstant(45678)] DateTime date) { }

    private static string Format(object? value)
    {
        if (value == null) return "null";
        if (ReferenceEquals(value, DBNull.Value)) return "dbnull";
        if (ReferenceEquals(value, Missing.Value)) return "missing";
        if (value is DateTime date) return "ticks=" + date.Ticks;
        return value.GetType().Name + "=" + value;
    }

    private static void Inspect(MethodBase method)
    {
        foreach (var parameter in method.GetParameters())
        {
            Console.WriteLine(parameter.HasDefaultValue);
            Console.WriteLine(Format(parameter.DefaultValue));
            GC.Collect();
            Console.WriteLine(Format(parameter.RawDefaultValue));
        }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Inspect(typeof(Program).GetMethod(nameof(Values))!);
        Inspect(typeof(Program).GetMethod(nameof(Tags))!);
    }
}
