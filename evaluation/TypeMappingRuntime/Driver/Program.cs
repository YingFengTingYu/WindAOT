using Dn2Cpp;

if (args.Length != 2)
    throw new ArgumentException("Expected the original TypeMappingRuntime.dll and a fresh output directory.");
return TranspileDriver.RunConsole(new TranspileOptions
{
    Input = Path.GetFullPath(args[0]),
    TypeMapEntryAssembly = Path.GetFileNameWithoutExtension(args[0]),
    OutDir = Path.GetFullPath(args[1]),
    AutoRef = true,
    UseILDiet = true,
    TargetOS = OperatingSystem.IsWindows() ? "windows" : "linux",
    InvariantGlobalization = true,
    MaxDegreeOfParallelism = 1,
    EmitWebGcLiveness = false
});
