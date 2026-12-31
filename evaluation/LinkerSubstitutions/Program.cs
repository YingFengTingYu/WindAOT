using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Probe
{
    public enum Color { Red, Blue = -43 }
    private static int calls;
    private static bool Flag = Begin();
    private static bool Begin() { calls++; return Enabled(); }
    private static int Read() => throw new InvalidOperationException("unsubstituted");
    private static int Read(int value) => value + 1;
    private static void Notify(int value) => calls += value;
    private static bool Enabled() => true;
    [System.Diagnostics.CodeAnalysis.FeatureSwitchDefinition("Sample.Blue")]
    private static bool Configured => true;
    private static Color Selected() => Color.Red;
    private static int Fallback() => 1;

    // ILLink uses a substituted field value as branch evidence. It still
    // evaluates the original initializer and retains the field's contents.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Storage() => Flag;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Cleanup(bool fail)
    {
        try
        {
            if (fail) throw new InvalidOperationException("leave");
            return 29;
        }
        finally
        {
            if (Enabled()) throw new Exception("disabled");
            calls++;
        }
    }

    private static int Main()
    {
        if (Flag) return 1;
        if (Storage() || calls != 1) return 2;
        Notify(++calls);
        if (calls != 2) return 3;
        if (Enabled() || Read() != 456 || Read(10) != 11) return 4;
        if (Selected() != Color.Blue || Fallback() != -900) return 5;
        Func<int> invoke = Read;
        if (invoke() != 456) return 6;
        var method = typeof(Probe).GetMethod(nameof(Read), BindingFlags.Static | BindingFlags.NonPublic,
            null, Type.EmptyTypes, null);
        if (!Equals(method?.Invoke(null, null), 456)) return 7;
        var names = typeof(Probe).Assembly.GetManifestResourceNames();
        if (names.Length != 1 || names[0] != "Source") return 8;
        if (Cleanup(false) != 29 || calls != 3) return 9;
        try { Cleanup(true); return 10; }
        catch (InvalidOperationException ex) when (ex.Message == "leave") { }
        if (calls != 4) return 11;
        if (Configured) return 12;
        Console.WriteLine("Linker substitutions passed");
        return 100;
    }
}
