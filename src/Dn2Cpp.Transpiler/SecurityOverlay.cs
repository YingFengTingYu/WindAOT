using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Dn2Cpp;

// Apply an opt-in adapter to already verified framework modules, before
// either ILDiet or the untrimmed compilation. No runtime-pack file is edited.
// An alternate BCL must implement the same private .NET 11 contract.
internal sealed partial class SecurityOverlay : IDisposable
{
    private const string Adapter = "DnSecurity";
    private const string Crypto = "System.Security.Cryptography";
    private const string Security = "System.Net.Security";
    private const string X509 = Crypto + ".X509Certificates.";
    private readonly string _directory;
    private readonly string _adapter;
    private readonly bool _portableAppCrypto;
    private readonly bool _managedTls;
    private readonly bool _managedChain;
    private readonly TargetFrameworkSelection _framework;
    private readonly List<string> _files = new();

    private SecurityOverlay(string directory, TargetFrameworkSelection framework)
    {
        _directory = directory;
        _framework = framework;
        _adapter = Path.Combine(directory, Adapter + ".dll");
        _portableAppCrypto = framework.UsePortableAppCrypto;
        _managedTls = framework.Tls == ManagedCryptoRoute.MbedTls;
        _managedChain = framework.Chain == ManagedCryptoRoute.MbedTls;
    }

    internal static SecurityOverlay? Prepare(TargetFrameworkSelection? framework, List<string> paths)
    {
        if (framework == null || (!framework.UsePortableAppCrypto && framework.Tls != ManagedCryptoRoute.MbedTls &&
            framework.Chain != ManagedCryptoRoute.MbedTls))
            return null;
        using Stream payload = typeof(SecurityOverlay).Assembly.GetManifestResourceStream("WindAOT.Security.Adapter")
            ?? throw new InvalidDataException("Missing embedded WindAOT TLS adapter.");
        var result = new SecurityOverlay(Directory.CreateTempSubdirectory("windaot-security-").FullName, framework);
        try
        {
            result._files.Add(result._adapter);
            using (Stream output = File.Open(result._adapter, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                payload.CopyTo(output);
            paths.Add(result._adapter);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (string file in _files) File.Delete(file);
        Directory.Delete(_directory);
    }

    internal void Apply(AssemblyLoadSet set)
    {
        var indexes = Enumerable.Range(0, set.Paths.Count);
        var adapterIndexes = indexes.Where(i => set.AssemblyName(i).Equals(Adapter, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (adapterIndexes is not [int adapterIndex] || set.Paths[adapterIndex] != _adapter)
            throw new InvalidDataException($"The {Adapter} assembly is reserved for the verified TLS adapter.");
        using var resolver = new Resolver(set, _framework);
        var adapter = resolver.Load(adapterIndex).MainModule;
        if (_portableAppCrypto || _managedChain) Bind(Crypto, (module, pal) =>
        {
            if (_portableAppCrypto)
            {
                PatchAppKeys(module, pal);
                PatchAppCertificates(module, pal);
            }
            if (_managedChain) PatchChain(module, pal);
        });
        if (_managedTls) Bind(Security, PatchStream);

        void Bind(string name, Action<ModuleDefinition, ModuleDefinition> patch)
        {
            int[] matches = indexes.Where(i => set.AssemblyName(i).Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches is not [int index] || !set.TargetFrameworkIndexes.Contains(index))
                throw new InvalidDataException($"The Mbed TLS adapter needs exactly one verified {name} implementation.");
            var assembly = resolver.Load(index);
            var m = assembly.MainModule;
            if (assembly.Name.Version.Major != 11 || !m.Attributes.HasFlag(ModuleAttributes.ILOnly))
                throw new InvalidDataException($"The Mbed TLS adapter expects a .NET 11 IL implementation of {name}.");
            patch(m, adapter);
            // This private IL input is not the original signed assembly. Keep
            // the assembly reference identity and generate a new deterministic MVID.
            m.Attributes &= ~ModuleAttributes.StrongNameSigned;
            string output = Path.Combine(_directory, name + ".dll");
            _files.Add(output);
            assembly.Write(output, new WriterParameters { DeterministicMvid = true });
            set.Paths[index] = output;
        }
    }

    // Never ask Cecil's default resolver to search a GAC, working directory or
    // installed SDK while writing a target assembly.
    private sealed class Resolver(AssemblyLoadSet set, TargetFrameworkSelection framework) : IAssemblyResolver
    {
        private readonly Dictionary<int, AssemblyDefinition> _loaded = new();
        public AssemblyDefinition Load(int i)
        {
            if (_loaded.TryGetValue(i, out var a)) return a;
            var parameters = new ReaderParameters
            {
                AssemblyResolver = this, InMemory = true, ReadingMode = ReadingMode.Deferred
            };
            if (framework.OfficialWindowsApp && set.TargetFrameworkIndexes.Contains(i) &&
                set.AssemblyName(i) is Crypto or Security)
            {
                byte[] image = File.ReadAllBytes(set.Paths[i]);
                framework.CheckSecurityReadyToRun(set.AssemblyName(i), image);
                a = AssemblyDefinition.ReadAssembly(new MemoryStream(image, writable: false), parameters);
                // Only the private Cecil output is written. Restore the original
                // platform-neutral IL shape, discarding the native R2R sections.
                a.MainModule.Architecture = TargetArchitecture.I386;
                a.MainModule.Attributes = ModuleAttributes.ILOnly;
            }
            else
                a = AssemblyDefinition.ReadAssembly(set.Paths[i], parameters);
            _loaded.Add(i, a);
            return a;
        }
        public AssemblyDefinition Resolve(AssemblyNameReference name)
        {
            foreach (int i in set.TargetFrameworkIndexes)
                if (set.AssemblyName(i) == name.Name) return Load(i);
            throw new AssemblyResolutionException(name);
        }
        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => Resolve(name);
        public void Dispose()
        {
            foreach (var assembly in _loaded.Values) assembly.Dispose();
        }
    }

    private static TypeDefinition Type(ModuleDefinition m, string name) => m.GetType(name)
        ?? throw new InvalidDataException($"TLS adapter requires {name} in {m.Name}.");

    private static MethodDefinition Require(TypeDefinition type, string name, string result, params string[] parameters)
    {
        var matches = type.Methods.Where(m => m.Name == name && m.HasBody && !m.IsStatic && !m.HasGenericParameters &&
            m.ReturnType.FullName == result && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters)).ToArray();
        return matches is [var entry] ? entry : throw new InvalidDataException(
            $"Incompatible .NET 11 TLS contract at {type.FullName}::{name}({string.Join(", ", parameters)}).");
    }

    private void PatchChain(ModuleDefinition m, ModuleDefinition adapter)
    {
        var chain = Type(m, X509 + "X509Chain");
        var build = Require(chain, "Build", "System.Boolean", X509 + "X509Certificate2", "System.Boolean");
        foreach (var (name, type) in new[]
        {
            ("_syncRoot", "System.Object"), ("_chainElements", X509 + "X509ChainElementCollection"),
            ("_lazyChainStatus", X509 + "X509ChainStatus[]"), ("_useMachineContext", "System.Boolean")
        })
            if (chain.Fields.Count(f => !f.IsStatic && f.Name == name && f.FieldType.FullName == type) != 1)
                throw new InvalidDataException($"Incompatible .NET 11 TLS field X509Chain.{name}.");
        Require(Type(m, X509 + "X509ChainElement"), ".ctor", "System.Void",
            X509 + "X509Certificate2", X509 + "X509ChainStatus[]", "System.String");
        Require(Type(m, X509 + "X509ChainElementCollection"), ".ctor", "System.Void", X509 + "X509ChainElement[]");
        string entry = _framework.WindowsAppModel == null ? "Build" : "BuildWindowsApp";
        var target = Type(adapter, "WindAOT.Security.ChainPal").Methods.Single(x => x.IsStatic && x.Name == entry);
        build.Body = new MethodBody(build);
        ILProcessor il = build.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Call, m.ImportReference(target));
        il.Emit(OpCodes.Ret);
    }

    private static void PatchStream(ModuleDefinition m, ModuleDefinition adapter)
    {
        const string net = "System.Net.Security.";
        const string fieldName = "__windAotSession";
        var stream = Type(m, net + "SslStream");
        var pal = Type(adapter, "WindAOT.Security.StreamPal");
        if (!stream.IsAutoLayout || stream.Fields.Any(f => f.Name == fieldName))
            throw new InvalidDataException("Incompatible .NET 11 SslStream layout.");

        // Keep the original AuthenticatedStream base call, option initialization,
        // and encryption-policy validation. Leave the platform-specific callback
        // registration (e.g. the Android proxy) exclusively to the system route.
        var ctor = Require(stream, ".ctor", "System.Void", "System.IO.Stream", "System.Boolean",
            net + "RemoteCertificateValidationCallback", net + "LocalCertificateSelectionCallback", net + "EncryptionPolicy");
        var create = Require(pal, ".ctor", "System.Void", stream.FullName, "System.IO.Stream",
            net + "RemoteCertificateValidationCallback", net + "LocalCertificateSelectionCallback", net + "EncryptionPolicy");
        var body = ctor.Body;
        var markers = body.Instructions.Where(i => i.Operand is MethodReference method &&
            method.DeclaringType.FullName == net + "SslAuthenticationOptions" &&
            method.Name == "set_CertSelectionDelegate").ToArray();
        if (markers is not [var last] || body.HasExceptionHandlers)
            throw new InvalidDataException("Incompatible .NET 11 SslStream constructor.");
        var il = body.GetILProcessor();
        while (last.Next != null) il.Remove(last.Next);
        if (body.Instructions.Any(i => i.Operand is Mono.Cecil.Cil.Instruction[] ||
            i.Operand is Mono.Cecil.Cil.Instruction target && !body.Instructions.Contains(target)) ||
            !body.Instructions.Any(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference method &&
                method.DeclaringType.FullName == net + "AuthenticatedStream" && method.Name == ".ctor"))
            throw new InvalidDataException("Incompatible .NET 11 SslStream initialization.");
        var field = new FieldDefinition(fieldName, FieldAttributes.Private | FieldAttributes.InitOnly, m.ImportReference(pal));
        stream.Fields.Add(field);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        foreach (var p in ctor.Parameters.Skip(2)) il.Emit(OpCodes.Ldarg, p);
        il.Emit(OpCodes.Newobj, m.ImportReference(create));
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);

        // All public instance entry points of this internal adapter match the
        // framework contract exactly. Keep the convenience and APM overloads.
        foreach (var target in pal.Methods.Where(x => x.IsPublic && !x.IsStatic && !x.IsConstructor))
        {
            var method = Require(stream, target.Name, target.ReturnType.FullName,
                target.Parameters.Select(x => x.ParameterType.FullName).ToArray());
            method.Body = new MethodBody(method);
            il = method.Body.GetILProcessor();
            var done = il.Create(OpCodes.Ret);
            if (method.Name == "CloseContext")
            {
                // A finalizer may run after an exception in the constructor.
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Brfalse, done);
            }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
            il.Emit(OpCodes.Callvirt, m.ImportReference(target));
            il.Append(done);
        }
        var unsupported = m.ImportReference(pal.Methods.Single(x => x.IsStatic && x.Name == "LegacyCipherInfo"));
        foreach (string name in new[] { "CipherAlgorithm", "CipherStrength", "HashAlgorithm", "HashStrength",
            "KeyExchangeAlgorithm", "KeyExchangeStrength" })
        {
            var method = stream.Properties.SingleOrDefault(p => p.Name == name)?.GetMethod
                ?? throw new InvalidDataException($"Incompatible .NET 11 SslStream property {name}.");
            method.Body = new MethodBody(method);
            il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Call, unsupported);
            il.Emit(OpCodes.Throw);
        }
    }
}
