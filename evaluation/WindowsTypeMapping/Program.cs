using System.Runtime.InteropServices;

#if !SKIP_TARGET
[assembly: TypeMapAssemblyTarget<Provider.Group>("WindowsMapProvider")]
#endif

static class Program
{
    sealed class Unused;

    [UnmanagedCallersOnly(EntryPoint = "Always")]
    static int Always() => 1;

    [UnmanagedCallersOnly(EntryPoint = "Conditional", AssociatedSourceType = typeof(Unused))]
    static int Conditional() => 2;

    [UnmanagedCallersOnly(EntryPoint = "CastVector", AssociatedSourceType = typeof(Provider.CastOnly[]))]
    static int CastVector() => 3;

    static int Main()
    {
#if SKIP_TARGET
        return Provider.Check(false);
#else
        return Provider.Check(true);
#endif
    }
}
