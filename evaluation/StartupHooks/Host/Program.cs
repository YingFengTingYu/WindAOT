using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

internal static class StartupHook
{
    public static void Initialize() => HookLog.Record("H");
}

internal static class Program
{
    [ModuleInitializer]
    internal static void Begin() => HookLog.Record("M");

    [DynamicDependency(nameof(StartupHook.Initialize), typeof(StartupHook))]
    static void Main(string[] args)
    {
        var context = AssemblyLoadContext.Default;
        if (context.LoadFromAssemblyName(new AssemblyName("hooklibrary")) != typeof(HookLog).Assembly)
            throw new Exception("Assembly identity");
        if (Type.Delimiter != '.') throw new Exception("Type.Delimiter");
        string calls = HookLog.Read();
        Console.WriteLine(calls);
        if (calls != (args.Length == 0 ? "M" : args[0])) throw new Exception("Startup order");
    }
}
