// Loaded only in the managed compiler processes spawned by export_compare.
// Observe all of their worker threads without adding dependencies to WindAOT.
internal static class StartupHook
{
    public static void Initialize() =>
        AppDomain.CurrentDomain.ProcessExit += static (_, _) =>
        {
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            Console.Error.WriteLine($"windperf-compiler-allocated: {bytes}");
        };
}
