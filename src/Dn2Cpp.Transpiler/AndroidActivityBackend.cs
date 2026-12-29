using System.Reflection.Metadata;
using System.Text;

namespace Dn2Cpp;

// Shared by the importer, JNI host and managed emitter. The numbers belong
// to the generated JNI bridge, not to any Android or managed metadata token.
public sealed class AndroidActivityCallback
{
    public int Code { get; }
    public string ManagedName { get; }
    public string JavaName { get; }

    private AndroidActivityCallback(int code, string name)
    {
        Code = code;
        ManagedName = name;
        JavaName = "o" + name[1..];
    }

    public static IReadOnlyList<AndroidActivityCallback> Supported { get; } =
        Array.AsReadOnly<AndroidActivityCallback>([
            new(1, "OnStart"), new(2, "OnResume"), new(3, "OnPause"),
            new(4, "OnStop"), new(5, "OnRestart"), new(6, "OnDestroy")
        ]);
}

// The Java launcher creates the native Activity first. Its managed constructor
// and lifecycle overrides have no managed Main or call site.
internal sealed class AndroidActivityBackend(string assemblyName, string typeName,
    IReadOnlyList<AndroidActivityCallback> lifecycle) : IEmitBackend, ICallIntrinsics
{
    private const string Platform = "Mono.Android";
    private const string Activity = "Android.App.Activity";
    private const string Bundle = "Android.OS.Bundle";

    public string RuntimeHeader => "windaot_activity.h";
    public ICallIntrinsics CallIntrinsics => this;

    public void ConfigureILDiet(ILDietRootPolicy policy, IReadOnlyList<string> paths, TranspileOptions options)
    {
        policy.MethodRoots.Add((assemblyName, typeName, ".ctor"));
        policy.MethodRoots.Add((assemblyName, typeName, "OnCreate"));
        foreach (var callback in lifecycle)
            policy.MethodRoots.Add((assemblyName, typeName, callback.ManagedName));
        policy.TypeRoots.Add((Platform, Bundle));
    }

    private ClassInfo Launcher(IEnumerable<ClassInfo> classes) =>
        classes.Single(c => c.Module.Index == 0 && c.Module.AssemblyName == assemblyName && c.FullName == typeName);

    private static ClassInfo State(IEnumerable<ClassInfo> classes) =>
        classes.Single(c => c.Module.AssemblyName == Platform && c.FullName == Bundle);

    private static MethodInfo Constructor(ClassInfo launcher) => launcher.Methods.Single(m =>
        !m.IsStatic && m.Name == ".ctor" && m.Signature.ParameterTypes.Length == 0);

    private static MethodInfo Callback(ClassInfo launcher) => launcher.Methods.Single(m =>
        m.Name == "OnCreate" && m.IsVirtual && !m.IsStatic && m.Signature.ReturnType.IsVoid &&
        m.Signature.ParameterTypes is [{ Class: { FullName: Bundle, Module.AssemblyName: Platform } }]);

    private static MethodInfo Override(ClassInfo type, AndroidActivityCallback callback) =>
        type.Methods.Single(m => m.Name == callback.ManagedName && m.IsVirtual && !m.IsStatic &&
            m.Signature.ReturnType.IsVoid && m.Signature.ParameterTypes.Length == 0);

    public IEnumerable<ClassInfo> ExternallyAllocatedClasses(Compilation c)
    {
        var launcher = Launcher(c.Classes).EnsureMembers();
        yield return launcher;
        yield return State(c.Classes);
    }

    public IEnumerable<MethodInfo> AdditionalRootMethods(Compilation c)
    {
        var launcher = Launcher(c.Classes);
        yield return Constructor(launcher);
        yield return Callback(launcher);
        foreach (var callback in lifecycle)
            yield return Override(launcher, callback);
    }

    public bool ShouldSkipMethodBody(ClassInfo cls, MethodInfo method) => false;
    public bool TryEmitNewobj(MethodCompiler compiler, MethodInfo ctor) => false;

    public Action<MethodCompiler>? ResolveCall(MethodInfo callee, bool isCallvirt)
    {
        if (callee.Module.AssemblyName != Platform || callee.DeclaringClass.FullName != Activity
            || callee.IsStatic || !callee.Signature.ReturnType.IsVoid)
            return null;
        var args = callee.Signature.ParameterTypes;
        if (!isCallvirt && args.Length == 0 &&
            lifecycle.FirstOrDefault(c => c.ManagedName == callee.Name) is { } callback)
        {
            return mc => mc.Emit($"windaot_activity_base_event({Object(mc)}, {callback.Code}, \"{callback.JavaName}\");");
        }
        switch (callee.Name)
        {
            case ".ctor" when !isCallvirt && args.Length == 0:
                return static mc => mc.Emit($"windaot_bind_activity({Object(mc)});");
            case "OnCreate" when !isCallvirt &&
                args is [{ Class: { FullName: Bundle, Module.AssemblyName: Platform } }]:
                return static mc =>
                {
                    var state = Object(mc);
                    mc.Emit($"windaot_activity_base_create({Object(mc)}, {state});");
                };
            case "SetContentView" when args is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }]:
                return static mc =>
                {
                    var id = MethodCompiler.Cast(mc.Pop(), "int32_t");
                    mc.Emit($"windaot_activity_set_view({Object(mc)}, {id});");
                };
            default:
                return null;
        }
        static string Object(MethodCompiler mc) => MethodCompiler.Cast(mc.Pop(), "Dn2CppObject*");
    }

    public void EmitEpilogue(CppEmitter emitter, StringBuilder sb, IReadOnlyList<MethodInfo> cctors)
    {
        if (!emitter.TargetsAndroid || emitter.EntryPoint != null)
            throw new InvalidOperationException("An Android Activity must be an Android library.");
        var launcher = Launcher(emitter.Classes);
        var state = State(emitter.Classes);
        sb.AppendLine("void windaot_activity_start() {");
        sb.AppendLine("    Dn2CppTaskEntryScope scope;");
        emitter.EmitInitCalls(sb, cctors);
        sb.AppendLine("}");
        sb.AppendLine("void windaot_activity_create(bool restored) {");
        sb.AppendLine("    Dn2CppTaskEntryScope scope;");
        sb.AppendLine($"    auto* peer = ({launcher.CppStructName}*)dn2cpp_alloc(sizeof({launcher.CppStructName}));");
        sb.AppendLine($"    ((Dn2CppObject*)peer)->type = &{launcher.CppTypeInfoName};");
        sb.AppendLine("    windaot_activity_retain((Dn2CppObject*)peer);");
        sb.AppendLine($"    {Constructor(launcher).CppName}(peer);");
        sb.AppendLine($"    {state.CppStructName}* bundle = nullptr;");
        sb.AppendLine("    if (restored) {");
        sb.AppendLine($"        bundle = ({state.CppStructName}*)dn2cpp_alloc(sizeof({state.CppStructName}));");
        sb.AppendLine($"        ((Dn2CppObject*)bundle)->type = &{state.CppTypeInfoName};");
        sb.AppendLine("        windaot_activity_borrow_state((Dn2CppObject*)bundle);");
        sb.AppendLine("    }");
        sb.AppendLine($"    {Callback(launcher).CppName}(peer, bundle);");
        sb.AppendLine("}");
        sb.AppendLine("bool windaot_activity_dispatch(Dn2CppObject* peer, int event) {");
        sb.AppendLine("    Dn2CppTaskEntryScope scope;");
        sb.AppendLine("    switch (event) {");
        foreach (var callback in lifecycle)
            sb.AppendLine($"    case {callback.Code}: {Override(launcher, callback).CppName}(({launcher.CppStructName}*)peer); return true;");
        sb.AppendLine("    default: return false;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }
}
