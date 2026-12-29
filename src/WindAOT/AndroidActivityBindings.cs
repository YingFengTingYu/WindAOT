using Dn2Cpp;
using Mono.Cecil;

namespace WindAOT;

// Project only the SDK declarations implemented by the Java host. The input
// Activity, its method bodies and its attributes are never rewritten here.
// Do not pull Mono's native registration table, finalizers or cross-heap GC
// into an application that uses exclusively lifecycle-bound references.
internal static class AndroidActivityBindings
{
    internal static TranspileOptions Prepare(AndroidActivityInput app, TranspileOptions job, string scratch)
    {
        string PathOf(string name) => app.FrameworkPaths.Single(p => Path.GetFileName(p) == name);
        using var sdk = ModuleDefinition.ReadModule(PathOf("Mono.Android.dll"));
        using var interop = ModuleDefinition.ReadModule(PathOf("Java.Interop.dll"));
        string directory = Directory.CreateDirectory(Path.Combine(scratch, "activity-bindings")).FullName;
        static AssemblyDefinition Surface(ModuleDefinition module)
        {
            var name = module.Assembly.Name;
            return AssemblyDefinition.CreateAssembly(
                new AssemblyNameDefinition(name.Name, name.Version) { PublicKey = name.PublicKey },
                name.Name + ".dll", ModuleKind.Dll);
        }
        using var contract = Surface(sdk);
        using var java = Surface(interop);
        var target = contract.MainModule;
        var javaObject = interop.GetType("Java.Interop.JavaObject");
        if (javaObject?.BaseType?.FullName != "System.Object" || javaObject.HasGenericParameters)
            throw new InvalidDataException("Unexpected Java.Interop.JavaObject binding.");
        var peerBase = new TypeDefinition(javaObject.Namespace, javaObject.Name, javaObject.Attributes,
            java.MainModule.ImportReference(javaObject.BaseType));
        java.MainModule.Types.Add(peerBase);
        var types = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        TypeDefinition Project(TypeDefinition type)
        {
            if (types.TryGetValue(type.FullName, out var previous)) return previous;
            if (type.Module != sdk || type.IsNested || type.HasGenericParameters || type.IsValueType ||
                type.BaseType == null || types.Count >= 16)
                throw new InvalidDataException($"Unsupported SDK peer base type {type.FullName}");
            var copy = new TypeDefinition(type.Namespace, type.Name, type.Attributes);
            types.Add(type.FullName, copy);
            target.Types.Add(copy);
            copy.BaseType = type.BaseType.FullName == javaObject.FullName && type.BaseType.Scope.Name == "Java.Interop"
                ? target.ImportReference(peerBase) :
                Project(sdk.GetType(type.BaseType.FullName)
                    ?? throw new InvalidDataException($"Missing peer base type {type.BaseType.FullName}"));
            return copy;
        }

        var original = sdk.GetType("Android.App.Activity");
        var activity = Project(original);
        var bundle = Project(sdk.GetType("Android.OS.Bundle"));
        void Declare(string method, TypeReference? argument)
        {
            // AndroidActivityInput checked the matching RegisterAttribute and
            // the non-escaping uses of the receiver and Bundle before this step.
            var source = original.Methods.Single(m => m.Name == method && m.HasThis && m.HasBody &&
                m.ReturnType.MetadataType == MetadataType.Void &&
                (argument == null ? !m.HasParameters :
                 m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == argument.FullName));
            var declaration = new MethodDefinition(source.Name, source.Attributes, target.TypeSystem.Void)
            {
                ImplAttributes = MethodImplAttributes.InternalCall
            };
            if (argument != null) declaration.Parameters.Add(new ParameterDefinition(argument));
            activity.Methods.Add(declaration);
        }
        Declare(".ctor", null);
        Declare("OnCreate", bundle);
        foreach (var callback in app.Lifecycle)
            Declare(callback.ManagedName, null);
        Declare("SetContentView", target.TypeSystem.Int32);
        string Write(AssemblyDefinition definition)
        {
            string file = Path.Combine(directory, definition.MainModule.Name);
            definition.Write(file, new WriterParameters { DeterministicMvid = true });
            return file;
        }

        // Only this private compilation sees the reference surface. The exported
        // project contains no replacement SDK assembly and records the SDK inputs.
        return job with { References = [Write(java), Write(contract), PathOf("_Microsoft.Android.Resource.Designer.dll")] };
    }
}
