using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // Accept the CoreLib factory only when its IL actually constructs the
    // nongeneric cursor. Older libraries with different implementations keep
    // their existing path. The generic SZArrayHelper is a separate contract.
    internal static bool IsPlainArrayFactory(MethodInfo method)
    {
        if (method.Name != "GetEnumerator" || method.DeclaringClass.FullName != "System.Array"
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.Module != method.DeclaringClass.Module
            || method.Handle.IsNil || method.IsSynthetic || method.Rva == 0 || method.PInvoke is not null
            || method.Attributes != (MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final
                | MethodAttributes.NewSlot | MethodAttributes.HideBySig)
            || method.Signature is not { Header.RawValue: 0x20, ParameterTypes.Length: 0,
                ReturnType.Class.FullName: "System.Collections.IEnumerator" })
            return false;
        var reader = method.Module.Reader;
        var body = method.Module.PE.GetMethodBody(method.Rva).GetILBytes();
        if (body is not [0x02, 0x73, _, _, _, 0x06, 0x2a]) return false;
        int row = body[2] | body[3] << 8 | body[4] << 16;
        if (row == 0 || row > reader.MethodDefinitions.Count) return false;
        var constructor = reader.GetMethodDefinition(System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(row));
        var type = reader.GetTypeDefinition(constructor.GetDeclaringType());
        return reader.StringComparer.Equals(constructor.Name, ".ctor")
            && type.GetDeclaringType().IsNil && reader.StringComparer.Equals(type.Namespace, "System")
            && reader.StringComparer.Equals(type.Name, "ArrayEnumerator");
    }
}

internal sealed partial class Compilation
{
    internal MethodInfo? PlainArrayFactory { get; private set; }
    internal MethodInfo? PlainArraySlot { get; private set; }

    // Neither a type-name query nor a generic-only request needs this factory.
    // A direct System.Array call already marks the nongeneric interface slot.
    internal void ReachPlainArrayEnumerator()
    {
        if (PlainArrayFactory is not null || ArrayDispatchClass is not { } array
            || IsBoundedMethod(array.FullName, "GetEnumerator")
            || FindClassByFullName("System.Collections.IEnumerable") is not { } enumerable
            || enumerable.Module != array.Module)
            return;
        var slot = enumerable.EnsureMembers().Methods.FirstOrDefault(m => m.Name == "GetEnumerator"
            && !m.IsStatic && m.VtableSlot >= 0 && m.Signature.ParameterTypes.Length == 0);
        if (slot is null || !_usedVirtualDecls.Contains(slot)) return;
        var factory = array.EnsureMembers().Methods.FirstOrDefault(CoreIntrinsics.IsPlainArrayFactory);
        if (factory is null || !SameTypeArg(factory.Signature.ReturnType, slot.Signature.ReturnType)) return;
        PlainArrayFactory = factory;
        PlainArraySlot = slot;
        NoteReferencedType(enumerable);
        Reach(factory);
        DrainReachability();
    }
}
