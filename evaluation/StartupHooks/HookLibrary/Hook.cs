using System.Diagnostics.CodeAnalysis;

public static class HookLog
{
    private static string _calls = "";
    public static void Record(string value) => _calls += value;

    [DynamicDependency("Initialize", typeof(StartupHook))]
    public static string Read() => _calls;
}

internal static class StartupHook
{
    private static void Initialize() => HookLog.Record("L");
}
