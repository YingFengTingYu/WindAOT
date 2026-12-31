using System.Runtime.InteropServices;
using Dn2Cpp;
using Fixtures;
using Mono.Cecil;
using Mono.Cecil.Cil;

[assembly: TypeMapAssemblyTarget<Family<int>.Group>("Provider, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null")]
[assembly: TypeMapAssemblyTarget<Family<string>.Group>("Provider")]
[assembly: TypeMap<Family<int>.Group>("local", typeof(Program))]
[assembly: TypeMapAssociation<Family<int>.Group>(typeof(Family<Shared.Duplicate>), typeof(Left.Same))]
[assembly: TypeMapAssemblyTarget<Loop>("Provider")]
[assembly: TypeMapAssemblyTarget<Loop>("Provider")]
[assembly: TypeMapAssemblyTarget<BadExternal>("Provider")]
[assembly: TypeMap<BadExternal>("duplicate", typeof(Right.Same))]
[assembly: TypeMapAssociation<BadExternal>(typeof(Program), typeof(Left.Same))]
[assembly: TypeMap<BadProxy>("valid", typeof(Left.Same))]
[assembly: TypeMapAssociation<BadProxy>(typeof(Left.Same), typeof(Right.Same))]
[assembly: TypeMapAssociation<BadProxy>(typeof(Left.Same), typeof(Program))]
[assembly: TypeMapAssemblyTarget<Missing>("Does.Not.Exist")]

static void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
}

static bool Live(TypeDefinition? type, string name) =>
    type?.Methods.Any(m => m.Name == name && m.HasBody && m.Body.Instructions.Any(i => i.OpCode.Code == Code.Ret)) == true;

static void Synthetic()
{
    string entry = typeof(Program).Assembly.Location;
    var references = new[]
    {
        typeof(Loop).Assembly.Location, typeof(object).Assembly.Location,
        System.Reflection.Assembly.Load("System.Runtime").Location,
        System.Reflection.Assembly.Load("System.Runtime.InteropServices").Location
    };
    using var maps = TypeMappingCatalog.ReadFiles(entry, references);
    var groups = maps.Groups.Values.ToDictionary(g => g.Group.FullName);
    TypeMappingGroup Find<T>() => groups[typeof(T).FullName!];
    Check(groups.Count == 6 && !groups.ContainsKey(typeof(Hidden).FullName!), "target traversal leaked another group");
    Check(Find<Loop>().External.Count == 1, "duplicate target or cycle");
    var bad = Find<BadExternal>();
    Check(bad.ExternalError is BadImageFormatException && bad.Proxies.Count == 1, "duplicate external key");
    Check(Find<BadProxy>().ProxyError is BadImageFormatException && Find<BadProxy>().External.Count == 1,
        "duplicate proxy key");
    Check(Find<Missing>().ExternalError is FileNotFoundException && Find<Missing>().ProxyError is FileNotFoundException,
        "missing target must invalidate both directions");
    var first = groups.Values.Single(g => g.Group is GenericInstanceType t && t.GenericArguments[0].Name == "Int32");
    var second = groups.Values.Single(g => g.Group is GenericInstanceType t && t.GenericArguments[0].Name == "String");
    Check(first.External.Count == 3 && second.External.Count == 1, "closed generic groups");
    Check(first.External["Case"].Target is GenericInstanceType nested && nested.GenericArguments.Count == 2
        && nested.GenericArguments[1] is ArrayType { IsVector: true }, "closed nested generic target");
    Check(first.External["case"].TrimTarget is ArrayType { Rank: 2 } && first.External["Case"].TrimTarget is null,
        "case-sensitive keys and conditional trim");
    Check(first.Proxies.Count == 5 && first.Proxies[first.External["case"].Target].FullName == "Right.Same",
        "source to proxy lookup");
    var namesakes = first.Proxies.Keys.OfType<GenericInstanceType>()
        .Where(t => t.GenericArguments[0].FullName == "Shared.Duplicate").ToArray();
    Check(namesakes.Length == 2 && namesakes.Select(t => t.GenericArguments[0].Resolve().Module).Distinct().Count() == 2
        && first.Proxies[namesakes[0]].FullName != first.Proxies[namesakes[1]].FullName,
        "same generic argument name in different assemblies");
    Check(maps.GetGroup(first.External["case"].Target).External.Count == 0, "unknown group");
    var clrExternal = TypeMapping.GetOrCreateExternalTypeMapping<Family<int>.Group>();
    var clrProxies = TypeMapping.GetOrCreateProxyTypeMapping<Family<int>.Group>();
    Check(clrExternal["local"] == typeof(Program)
        && clrExternal["Case"] == typeof(Family<Left.Same>.Nested<byte[]>)
        && clrExternal["case"] == typeof(Left.Same), "CoreCLR external map");
    Check(clrProxies[typeof(Left.Same)] == typeof(Right.Same)
        && clrProxies[typeof(Family<Right.Same>)] == typeof(Left.Same)
        && clrProxies[typeof(Family<Shared.Duplicate>)] == typeof(Left.Same), "CoreCLR proxy map");
    Console.WriteLine("PASS synthetic groups, nested generics, conditional entries, cycles, conflicts and CoreCLR maps");
}

static void Android(string directory)
{
    string app = Path.Combine(directory, "AndroidApp1.dll");
    string[] references = Directory.GetFiles(directory, "*.dll");
    using var maps = TypeMappingCatalog.ReadFiles(app, references, "_Microsoft.Android.TypeMaps");
    var peers = maps.Groups.Values.Single(g => g.Group.FullName == "Java.Lang.Object");
    var dictionaries = maps.Groups.Values.Single(g => g.Group.FullName == "Android.Runtime.JavaDictionary");
    Check(maps.Groups.Count == 2 && peers.External.Count == 7334 && peers.Proxies.Count == 9077
        && peers.External.Values.Count(v => v.TrimTarget != null) == 7319, "SDK 37.2.31 peer candidates");
    Check(dictionaries.External.Count == 648 && dictionaries.Proxies.Count == 0
        && dictionaries.External.Values.All(v => v.TrimTarget is GenericInstanceType), "dictionary candidates");
    var initialize = maps.EntryAssembly!.MainModule.GetType("Microsoft.Android.Runtime.TypeMapLoader")
        .Methods.Single(m => m.Name == "Initialize");
    var requests = initialize.Body.Instructions.Select(i => i.Operand).OfType<GenericInstanceMethod>()
        .Where(m => m.DeclaringType.FullName == "System.Runtime.InteropServices.TypeMapping").ToArray();
    Check(requests.Length == 2 && requests.All(m => maps.GetGroup(m.GenericArguments.Single()) == peers),
        "SDK loader group lookup");
    foreach (var group in maps.Groups.Values)
    {
        foreach (var entry in group.External.Values)
            Check(entry.Target.Resolve() != null && (entry.TrimTarget == null || entry.TrimTarget.Resolve() != null),
                "unresolved external entry " + entry);
        foreach (var (source, target) in group.Proxies)
            Check(source.Resolve() != null && target.Resolve() != null, $"unresolved proxy {source} -> {target}");
    }
    var appPeer = peers.Proxies.Single(e => e.Key.FullName == "AndroidApp1.MainActivity");
    var proxy = appPeer.Value.Resolve();
    var external = peers.External["scrc64cd76bcd5cd029550/MainActivity"];
    Check(external.TrimTarget is null && proxy == external.Target.Resolve(), "Activity ACW identity");
    Check(appPeer.Key.Resolve().Module.Assembly.Name.Name == "AndroidApp1"
        && proxy.Module.Assembly.Name.Name == "_AndroidApp1.TypeMap", "source and provider identities");
    Check(proxy.Methods.Count(m => m.CustomAttributes.Any(a =>
        a.AttributeType.FullName == "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute")) == 2,
        "SDK generated callbacks");
    Console.WriteLine($"PASS SDK {references.Length} assemblies, {peers.External.Count} peers, {peers.Proxies.Count} associations, {dictionaries.External.Count} dictionary entries");
    Console.WriteLine($"{initialize.Module.Assembly.Name.Name} 0x{initialize.MetadataToken.ToUInt32():x8} {initialize.FullName}");
    foreach (var type in new[] { peers.Group.Resolve(), appPeer.Key.Resolve(), proxy })
        Console.WriteLine($"{type.Module.Assembly.Name.Name} {type.Module.Mvid} 0x{type.MetadataToken.ToUInt32():x8} {type.FullName}");
    foreach (var method in proxy.Methods)
        Console.WriteLine($"{method.Module.Assembly.Name.Name} 0x{method.MetadataToken.ToUInt32():x8} {method.Name}");
}

static void TrimSynthetic(string output)
{
    var request = new DietRequest
    {
        Input = typeof(TrimProbe.Entry).Assembly.Location, Output = Path.Combine(output, "maps"),
        TypeMapEntryAssembly = "TrimProbe"
    };
    request.References.AddRange([typeof(object).Assembly.Location,
        System.Reflection.Assembly.Load("System.Runtime").Location,
        System.Reflection.Assembly.Load("System.Runtime.InteropServices").Location,
        typeof(Exports).Assembly.Location]);
    var result = DietRunner.Run(request, log: Console.Out);
    using var maps = result.OpenTypeMappings();
    foreach (var group in maps.Groups.Values)
        Console.WriteLine($"trim {group.Group}: external={string.Join(",",group.External.Keys)} proxies={string.Join(",",group.Proxies.Keys)}");
    var selected = maps.Groups.Values.Single(g => g.Group is GenericInstanceType);
    Check(selected.External.Keys.Order().SequenceEqual(["always", "array", "cascade", "generic", "metadata", "pair"]),
        "conditional closure");
    Check(selected.Proxies.Keys.Select(k => k.FullName).Order().SequenceEqual([
        "TrimProbe.Child", "TrimProbe.ConstructedLater", "TrimProbe.GenericChild`1<System.Int32>",
        "TrimProbe.GenericParent`1<System.Int32>", "TrimProbe.Parent`1<System.Int32>"]), "construction closure");
    Check(maps.Groups.Values.Single(g => g.Group.Name == "ExternalOnly") is { Proxies.Count: 0, External.Count: 1 }
        && maps.Groups.Values.Single(g => g.Group.Name == "ProxyOnly") is { Proxies.Count: 1, External.Count: 0 },
        "direction closure");
    var module = maps.EntryAssembly!.MainModule;
    var first = module.GetType("TrimProbe.First");
    Check(Live(first, ".ctor") && Live(first, "Register") && Live(first, "Callback")
        && Live(module.GetType("TrimProbe.Second"), "Register"), "proxy bodies and used unnamed callback");
    Check(!Live(module.GetType("TrimProbe.Dormant"), "NotAnExport"), "unused unnamed callback");
    Check(Live(module.GetType("TrimProbe.Entry"), "Export"), "named export");
    Console.WriteLine("PASS usage-based maps, direction, generic bases, metadata-only targets and live methods");
    CheckExports(result, false, false);
    request.UnmanagedEntryPointAssemblies.Add("Provider");
    Check(request.GetContractDigest() != result.Contract, "UCO scope missing from request digest");
    request.Output = Path.Combine(output, "exports");
    var scoped = DietRunner.Run(request, log: TextWriter.Null);
    CheckExports(scoped, true, false);
    request.TypeMapEntryAssembly = null;
    Check(request.GetContractDigest() != scoped.Contract, "map selection missing from request digest");
    request.UnmanagedEntryPointAssemblies.Clear();
    request.Output = Path.Combine(output, "default");
    var original = DietRunner.Run(request, log: TextWriter.Null);
    CheckExports(original, true, true);
    Check(original.TypeMapEntryAssembly is null, "default request should not change type map policy");
    Console.WriteLine("PASS named/unnamed UCO roots, assembly scope, digest and opt-out behavior");

    request.UseEntryPointTypeMaps = true;
    Check(request.GetContractDigest() != original.Contract, "entry point maps missing from request digest");
    request.Output = Path.Combine(output, "entrypoint");
    var executable = DietRunner.Run(request, log: TextWriter.Null);
    CheckExports(executable, true, true);
    // The legacy export policy independently seeds First.Callback. Scope
    // exports to named methods to isolate the map's own dependencies.
    request.UnmanagedEntryPointAssemblies.Add("TrimProbe");
    request.Output = Path.Combine(output, "entrypoint-scoped");
    var named = DietRunner.Run(request, log: TextWriter.Null);
    CheckExports(named, false, false);
    using var executableMaps = named.OpenTypeMappings();
    var entry = executableMaps.Groups.Values.Single(g => g.Group is GenericInstanceType);
    Check(entry.External.ContainsKey("always") && !entry.External.ContainsKey("dead"), "executable map filtering");
    Check(entry.Proxies.Keys.All(k => k.Name != "ConstructedLater"), "metadata-only map activated a constructor");
    Console.WriteLine("PASS executable maps, metadata-only targets and legacy export scope");

    static void CheckExports(DietResult result, bool named, bool callback)
    {
        using var provider = AssemblyDefinition.ReadAssembly(result.Assemblies.Single(a => a.Name == "Provider").Path);
        var exports = provider.MainModule.GetType("Fixtures.Exports");
        Check(Live(exports, "Named") == named && Live(exports, "Callback") == callback,
            $"provider export scope: named={named}, callback={callback}");
    }
}

static void TrimAndroid(string directory, string output)
{
    var request = new DietRequest
    {
        Input = Path.Combine(directory, "AndroidApp1.dll"), Output = output,
        TypeMapEntryAssembly = "_Microsoft.Android.TypeMaps", TargetOS = "android"
    };
    request.References.AddRange(Directory.GetFiles(directory, "*.dll").Where(p => p != request.Input).Order());
    request.RewriteAssemblies.Add("Microsoft.Android.Runtime.NativeAOT");
    foreach (string line in File.ReadLines(Path.Combine(directory, "..", "link", "AndroidApp1.ilc.rsp")))
    {
        const string unmanaged = "--generateunmanagedentrypoints:";
        if (line.StartsWith(unmanaged, StringComparison.Ordinal))
            request.UnmanagedEntryPointAssemblies.Add(line[unmanaged.Length..].Split(',')[0]);
        if (!line.StartsWith("--feature:", StringComparison.Ordinal)) continue;
        string[] pair = line[10..].Split('=');
        if (pair[0] == "System.Globalization.Invariant") request.InvariantGlobalization = bool.Parse(pair[1]);
        else request.FeatureSwitches[pair[0]] = bool.Parse(pair[1]);
    }
    var result = DietRunner.Run(request, log: Console.Out);
    using var maps = result.OpenTypeMappings();
    foreach (var group in maps.Groups.Values)
        Console.WriteLine($"trim {group.Group}: external={group.External.Count} proxies={group.Proxies.Count}");
    var peers = maps.Groups.Values.Single(g => g.Group.FullName == "Java.Lang.Object");
    Check(peers.External.Count is >= 15 and < 3667 && peers.Proxies.Count is > 0 and < 4539, "peer bounds");
    Check(maps.Groups.Values.Single(g => g.Group.FullName == "Android.Runtime.JavaDictionary").External.Count == 0,
        "unobserved dictionary argument pairs");
    var proxy = peers.External["scrc64cd76bcd5cd029550/MainActivity"].Target.Resolve();
    var peer = peers.Proxies.Single(e => e.Key.FullName == "AndroidApp1.MainActivity");
    Check(proxy == peer.Value.Resolve(), "trimmed Activity proxy");
    Check(Live(peer.Key.Resolve(), ".ctor") && Live(peer.Key.Resolve(), "OnCreate"), "Activity bodies");
    Check(peers.External.ContainsKey("scrc64075604a258d4742a/UncaughtExceptionMarshaler"), "runtime peer");
    foreach (string name in new[] { ".ctor", "CreateInstance", "RegisterNatives", "n_onCreate_uco_0", "nctor_0_uco" })
        Check(Live(proxy, name), "live Activity proxy " + name);
    foreach (var method in proxy.Methods)
        Console.WriteLine($"trim {method.Module.Assembly.Name.Name} 0x{method.MetadataToken.ToUInt32():x8} {method.Name}");
    Console.WriteLine("PASS trimmed SDK Activity, proxy bodies, runtime peer and callbacks");
}

Synthetic();
if (args is ["--trim", var output])
{
    TrimSynthetic(output);
    return;
}
if (args.Length > 0) Android(args[0]);
if (args.Length > 1) TrimAndroid(args[0], args[1]);

sealed class BadProxy;
sealed class Missing;
namespace Shared { internal class Duplicate; }
