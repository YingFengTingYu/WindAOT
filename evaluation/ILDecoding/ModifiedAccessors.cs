using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dn2Cpp;

// C# cannot declare overloads differing only by custom modifiers.
internal static class ModifiedAccessors
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Read")]
    static extern int Plain([UnsafeAccessorType("Target, Fixture")] object target);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Read")]
    static extern ref readonly int ReadOnly([UnsafeAccessorType("Target, Fixture")] object target);

    enum Modifier { None, Required, Optional, Other, Unavailable }

    public static void Check()
    {
        using var source = new PEReader(File.OpenRead(typeof(ModifiedAccessors).Assembly.Location));
        using var runtime = new PEReader(File.OpenRead(Assembly.Load("System.Runtime").Location));
        using var core = new PEReader(File.OpenRead(typeof(object).Assembly.Location));
        var caller = source.GetMetadataReader();

        Test(nameof(Plain), 0, Modifier.Optional);
        Test(nameof(Plain), 1, Modifier.Required, Modifier.None);
        Test(nameof(Plain), -1, Modifier.Required, Modifier.Optional);
        Test(nameof(Plain), -1, Modifier.Unavailable, Modifier.Optional);
        Test(nameof(ReadOnly), 2, Modifier.Optional, Modifier.Other, Modifier.Required);
        Test(nameof(ReadOnly), 1, Modifier.Unavailable, Modifier.Required);
        Test(nameof(ReadOnly), -1, Modifier.Other, Modifier.Optional);

        void Test(string accessor, int expected, params Modifier[] modifiers)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName("Fixture"), typeof(object).Assembly);
            var type = assembly.DefineDynamicModule("Fixture").DefineType("Target", TypeAttributes.Abstract);
            bool byref = accessor == nameof(ReadOnly);
            foreach (var modifier in modifiers)
            {
                bool unavailable = modifier == Modifier.Unavailable;
                var method = type.DefineMethod("Read", MethodAttributes.Public |
                    (unavailable ? MethodAttributes.Abstract | MethodAttributes.Virtual : 0),
                    CallingConventions.HasThis, byref ? typeof(int).MakeByRefType() : typeof(int),
                    modifier == Modifier.Required ? [typeof(InAttribute)] : modifier == Modifier.Other ? [typeof(OutAttribute)] : null,
                    modifier == Modifier.Optional ? [typeof(InAttribute)] : null, Type.EmptyTypes, null, null);
                if (unavailable) continue;
                var il = method.GetILGenerator();
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Throw);
            }
            type.CreateType();
            using var bytes = new MemoryStream();
            assembly.Save(bytes);
            bytes.Position = 0;
            using var pe = new PEReader(bytes);
            var fixture = pe.GetMetadataReader();
            MetadataReader[] images = [caller, runtime.GetMetadataReader(), core.GetMetadataReader(), fixture];
            var resolver = new RawAssemblyTypeResolver<MetadataReader>(images.Select(r =>
                (r, r.GetString(r.GetAssemblyDefinition().Name), r)));
            IEnumerable<(MetadataReader, TypeDefinitionHandle)> Candidates(string ns, string name) =>
                from reader in images
                from handle in reader.TypeDefinitions
                let t = reader.GetTypeDefinition(handle)
                where reader.StringComparer.Equals(t.Name, name) && reader.StringComparer.Equals(t.Namespace, ns)
                select (reader, handle);

            var stub = typeof(ModifiedAccessors).GetMethod(accessor, BindingFlags.NonPublic | BindingFlags.Static)!;
            var actual = UnsafeAccessorBinding.Bind(caller, (MethodDefinitionHandle)MetadataTokens.Handle(stub.MetadataToken),
                r => r, (r, token, check) => resolver.ResolveType(r, token, Candidates, check),
                (_, _) => UnsafeAccessorBinding.TypeShape.Reference,
                (scope, name) => resolver.ResolveNamed(caller, scope, name, Candidates), resolver.ForwardsTo);
            var methods = fixture.MethodDefinitions.Where(h => fixture.GetString(fixture.GetMethodDefinition(h).Name) == "Read");
            if (expected < 0 ? actual != null : actual != (fixture, (EntityHandle)methods.ElementAt(expected)))
                throw new Exception($"Wrong {accessor} selection for {string.Join(",", modifiers)}");
        }
    }
}
