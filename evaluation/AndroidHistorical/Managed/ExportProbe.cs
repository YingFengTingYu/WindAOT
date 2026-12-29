// Compiled with WindAOT's TargetProfile.cs by export.py. This experiment accepts
// only the fixed LegacyAbiProbe input and does not implement runtime pack discovery.
global using System;
global using System.IO;
global using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Dn2Cpp;
using Mono.Cecil;

string abi = args[0];
var profile = TargetProfile.Resolve("android", null, abi, abi == "mips64" ? "21" : "16");
string core = Path.GetFullPath("core/System.Private.CoreLib.dll");
using var module = ModuleDefinition.ReadModule(core);
var meta = module.Assembly.CustomAttributes.Where(a => a.AttributeType.Name == "AssemblyMetadataAttribute")
    .ToDictionary(a => (string)a.ConstructorArguments[0].Value, a => (string)a.ConstructorArguments[1].Value);
string id = "windaot-experimental-android-" + abi;
if (!profile.Experimental || profile.Endian != ByteOrder.Little ||
    meta["WindAOT.AndroidABI"] != profile.Abi || meta["WindAOT.RuntimeIdentifier"] != id ||
    meta["WindAOT.ByteOrder"] != "little" || meta["WindAOT.PointerBits"] != profile.PointerBits.ToString() ||
    meta["WindAOT.Experimental"] != "true" || meta["WindAOT.ArchitectureCode"] != args[1])
{
    Console.Error.WriteLine("CoreLib and target profile do not match.");
    return 2;
}

var options = new TranspileOptions
{
    Input = Path.GetFullPath("app/LegacyAbiProbe.dll"),
    TargetOS = profile.Platform,
    TargetFrameworkPaths = new Dictionary<string, string> { ["System.Private.CoreLib"] = core },
    AutoRef = true, UseILDiet = args[2] == "diet", ILDietOutput = Path.GetFullPath("il"),
    OutDir = Path.GetFullPath("generated"), TraceClosure = true, MaxDegreeOfParallelism = 1,
    EmitWebGcLiveness = false, UseFrameworkHttp = false, SplitBytes = 1024 * 1024
}.WithGlobalizationProperties("true", "true");
var status = TranspileDriver.RunConsole(options, out string? version);
if (status == 0)
    File.WriteAllText("profile.json", JsonSerializer.Serialize(new
    {
        profile.Abi, profile.Architecture, profile.InstructionSet, profile.PointerBits, profile.AndroidApi,
        privateId = id, version, options.InvariantGlobalization, options.UseILDiet
    }, new JsonSerializerOptions { WriteIndented = true }));
return status;
