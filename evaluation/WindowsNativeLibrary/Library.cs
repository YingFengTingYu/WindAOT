using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

[assembly: DisableRuntimeMarshalling]

static class Library
{
    static int starts;
    static int visits;

    [ModuleInitializer]
    internal static void Initialize() => Interlocked.Increment(ref starts);

    [UnmanagedCallersOnly(EntryPoint = "Visit", CallConvs = [typeof(CallConvStdcall)])]
    public static unsafe int Visit(char* text)
    {
        if (starts != 1 || text == null || *text != '雪') return -1;
        *text = '雨';
        return Interlocked.Increment(ref visits);
    }

    [UnmanagedCallersOnly(EntryPoint = "VisitCount")]
    public static int VisitCount() => Volatile.Read(ref visits);

    [UnmanagedCallersOnly(EntryPoint = "Echo")]
    public static char Echo(byte a, sbyte b, ushort c, short d, bool enabled, char value) =>
        a == 240 && b == -9 && c == 51000 && d == -1800 && enabled ? value : '\0';
}
