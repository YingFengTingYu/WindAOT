using System.Reflection.Metadata;
using System.Runtime.CompilerServices;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Read() => MetadataUpdater.IsSupported;

    static void Main()
    {
        Console.WriteLine(Read());
        var property = typeof(MetadataUpdater).GetProperty(nameof(MetadataUpdater.IsSupported))!;
        var getter = property.GetMethod!;
        var read = getter.CreateDelegate<Func<bool>>();
        GC.Collect();
        Console.WriteLine(read());
        Console.WriteLine((bool)getter.Invoke(null, null)!);
        Console.WriteLine((bool)property.GetValue(null)!);
        Console.WriteLine(Read());
    }
}
