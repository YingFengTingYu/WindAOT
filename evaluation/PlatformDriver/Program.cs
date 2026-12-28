using Dn2Cpp;
var (images, output, target, scan) = (args[0], args[1], args[2], args[3]);
if (Directory.Exists(output)) throw new InvalidOperationException("fresh folder only");
var paths = Directory.GetFiles(images, "*.dll").Where(p => Path.GetFileName(p) != "PlatformRoots.dll").OrderBy(p => p).ToArray();
var options = new TranspileOptions {
    Input=Path.Combine(images,"PlatformRoots.dll"), References=paths, AutoRef=true,
    UseILDiet=false, TraceClosure=true, Measure=true, OutDir=output, TargetOS=target == "-" ? null : target,
    IlcScanDirectory=scan=="-" ? null : scan, MaxDegreeOfParallelism=1,
    ReflectionRoots=["System.Enum, System.Private.CoreLib"], EmitWebGcLiveness=false,
};
try { return TranspileDriver.RunConsole(options); }
catch (NotSupportedException ex) { Console.Error.WriteLine(ex.Message); return 2; }
