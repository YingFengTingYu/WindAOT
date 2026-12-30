using Dn2Cpp;

if (args.Length is < 2 or > 3 || args.Length == 3 && args[2] != "--no-ildiet")
    throw new ArgumentException("Expected a probe DLL, a fresh output directory and optional --no-ildiet.");
return TranspileDriver.RunConsole(new TranspileOptions
{
    Input = Path.GetFullPath(args[0]),
    TypeMapEntryAssembly = Path.GetFileNameWithoutExtension(args[0]),
    OutDir = Path.GetFullPath(args[1]),
    AutoRef = true,
    UseILDiet = args.Length == 2,
    TargetOS = OperatingSystem.IsWindows() ? "windows" : "linux",
    InvariantGlobalization = true,
    MaxDegreeOfParallelism = 1,
    EmitWebGcLiveness = false
});
