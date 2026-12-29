using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // Mono has no managed snapshot field. CoreCLR and NativeAOT have a real
    // method body which clones the field and preserves the hosted fallback.
    internal static bool IsMonoCommandLineArgs(MethodInfo method)
    {
        if (method.Name != "GetCommandLineArgs" || method.DeclaringClass.FullName != "System.Environment"
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.DeclaringClass.Module != method.Module
            || method.Handle.IsNil || method.Rva != 0 || method.PInvoke is not null
            || method.ImplAttributes != MethodImplAttributes.InternalCall
            || method.Attributes != (MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig))
            return false;
        var reader = method.Module.Reader;
        var blob = reader.GetBlobReader(reader.GetMethodDefinition(method.Handle).Signature);
        return blob.RemainingBytes == 4 && blob.ReadByte() == 0 && blob.ReadByte() == 0
            && blob.ReadByte() == (byte)SignatureTypeCode.SZArray && blob.ReadByte() == (byte)SignatureTypeCode.String;
    }
}

internal sealed partial class Compilation
{
    internal bool UsesMonoCommandLineArgs { get; set; }
}

internal sealed partial class MethodCompiler
{
    private bool TryEmitMonoCommandLineArgs(MethodInfo method)
    {
        if (!CoreIntrinsics.IsMonoCommandLineArgs(method))
            return false;
        Comp.UsesMonoCommandLineArgs = true;
        var element = TypeDesc.MakePrimitive(PrimitiveTypeCode.String);
        Comp.NoteArrayElementType(element);
        Push(StackKind.Ref, "Dn2CppArrayRef*", "(dn2cpp_image_argv != nullptr ? dn2cpp_array_clone_ref(dn2cpp_image_argv)"
            + $" : dn2cpp_newarr_ref_t(0, {PreciseArrayTypeInfoExpr(element)}))");
        return true;
    }
}

internal sealed partial class CppEmitter
{
    internal string? CommandLineSlot { get; private set; }

    private void PrepareCommandLine(CppOutput o)
    {
        if (_c.UsesMonoCommandLineArgs)
        {
            o.Header.AppendLine("extern Dn2CppArrayRef* dn2cpp_image_argv;");
            o.BeginDataBlock().AppendLine("DN2CPP_GC_STATIC_ROOT Dn2CppArrayRef* dn2cpp_image_argv = nullptr;");
        }
        if (_backend is not ConsoleBackend || EntryPoint is null)
            return;
        if (_c.UsesMonoCommandLineArgs)
            CommandLineSlot = "dn2cpp_image_argv";
        else if (_c.FindClassByFullName("System.Environment") is { Module.AssemblyName: "System.Private.CoreLib" } env
            && _emit.Contains(env) && !IsOpaque(env)
            && env.Methods.Any(m => m.Name == "GetCommandLineArgs" && m.IsStatic && m.Rva != 0
                && _c.Reachable.Contains(m) && m.Signature.ParameterTypes.Length == 0
                && m.Signature.ReturnType is { Kind: TypeKind.SZArray, Element.IsString: true })
            && env.Fields.FirstOrDefault(f => f.Name == "s_commandLineArgs" && f.IsStatic && !f.IsThreadStatic
                && !f.IsLiteral && f.Type is { Kind: TypeKind.SZArray, Element.IsString: true }) is { } field)
            CommandLineSlot = field.CppStaticAccess;
        if (CommandLineSlot is not null)
            _c.NoteArrayElementType(TypeDesc.MakePrimitive(PrimitiveTypeCode.String));
    }
}
