using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal sealed record UnixWaitEntries(MethodInfo Factory, MethodInfo Wait, MethodInfo WaitMultiple,
        MethodInfo Delete, MethodInfo Abandoned, MethodInfo FromHandle, ClassInfo LocalWaitable);

    internal UnixWaitEntries? UnixWaits { get; private set; }

    // A Unix CoreLib SafeWaitHandle contains a GCHandle for a managed
    // WaitSubsystem object. Only the real factory can mark such a handle.
    private void NoteUnixWaitFactory(MethodInfo factory)
    {
        if (UnixWaits != null || !UsesUnixWaitSubsystem || !factory.IsStatic || factory.Rva == 0
            || factory.Module.AssemblyName != "System.Private.CoreLib"
            || factory.DeclaringClass.FullName != "System.Threading.WaitSubsystem"
            || factory.DeclaringClass.Module != factory.Module || factory.DeclaringClass.GenericArity != 0
            || factory.Signature.Header.RawValue != 0
            || factory.Signature.ReturnType.Class is not { FullName: "Microsoft.Win32.SafeHandles.SafeWaitHandle" } result
            || result.Module != factory.Module || factory.Signature.ParameterTypes is not [{ Class: { } input }]
            || input.Module != factory.Module || !input.IsInterface || input.Name != "IWaitableObject"
            || input.Module.Reader.GetTypeDefinition(input.Handle).GetDeclaringType() != factory.DeclaringClass.Handle)
            return;

        static bool Regular(MethodInfo m) => m.IsStatic && m.Rva != 0
            && m.Signature.Header.RawValue == 0 && m.Signature.GenericParameterCount == 0;
        static bool Scalar(TypeDesc type, PrimitiveTypeCode kind) =>
            type.Kind == TypeKind.Primitive && type.Primitive == kind;
        MethodInfo Find(string name, Func<MethodInfo, bool> matches) =>
            factory.DeclaringClass.EnsureMembers().Methods.FirstOrDefault(m =>
                m.Name == name && Regular(m) && matches(m))
            ?? throw new NotSupportedException($"Missing Unix WaitSubsystem.{name} contract.");

        var single = Find("Wait", m =>
            Scalar(m.Signature.ReturnType, PrimitiveTypeCode.Int32)
            && m.Signature.ParameterTypes is [var raw, var timeout, var interruptible]
            && Scalar(raw, PrimitiveTypeCode.IntPtr) && Scalar(timeout, PrimitiveTypeCode.Int32)
            && Scalar(interruptible, PrimitiveTypeCode.Boolean));
        var many = Find("Wait", m =>
            Scalar(m.Signature.ReturnType, PrimitiveTypeCode.Int32)
            && m.Signature.ParameterTypes is [{ Class: { } span }, var all, var timeout]
            && span.Module == factory.Module && span.IsByRefLike && span.IsValueType
            && GenericDefFullName(span) == "System.ReadOnlySpan"
            && span.Context.TypeArgs is [var element] && Scalar(element, PrimitiveTypeCode.IntPtr)
            && Scalar(all, PrimitiveTypeCode.Boolean) && Scalar(timeout, PrimitiveTypeCode.Int32));
        var delete = Find("DeleteHandle", m => m.Signature.ReturnType.IsVoid
            && m.Signature.ParameterTypes is [var raw] && Scalar(raw, PrimitiveTypeCode.IntPtr));

        var (module, handle) = RequireShimType("Dn2Cpp.Runtime", "UnixWaitResults", "Unix mutex waits")
            .FirstOrDefault(item => item.Module.AssemblyName == "Dn2Cpp.Runtime");
        var abandoned = module?.ClassMap[handle].EnsureMembers().Methods.FirstOrDefault(m =>
            m.Name == "ThrowAbandoned" && Regular(m) && m.Signature.ReturnType.IsVoid
            && m.Signature.ParameterTypes is [var index, { Class.FullName: "System.Threading.WaitHandle" }]
            && Scalar(index, PrimitiveTypeCode.Int32))
            ?? throw new NotSupportedException("Unix mutex waits need Dn2Cpp.Runtime.UnixWaitResults.ThrowAbandoned.");
        // Match the local objects accepted by WaitSubsystem.Wait(span).
        // The runtime must preserve their identity in a mixed wait even when
        // a native event splits the wait into several smaller probes.
        ClassInfo Nested(string name)
        {
            var reader = factory.Module.Reader;
            foreach (var nested in reader.GetTypeDefinition(factory.DeclaringClass.Handle).GetNestedTypes())
                if (reader.StringComparer.Equals(reader.GetTypeDefinition(nested).Name, name))
                    return EnsureShape(GetClass(factory.Module, nested));
            throw new NotSupportedException($"Missing Unix WaitSubsystem.{name} contract.");
        }
        var local = Nested("WaitableObject");
        var lookup = Nested("HandleManager").EnsureMembers().Methods.FirstOrDefault(m =>
            m.Name == "FromHandle" && Regular(m) && m.Signature.ReturnType.Class == input
            && m.Signature.ParameterTypes is [var raw] && Scalar(raw, PrimitiveTypeCode.IntPtr));
        if (lookup is null || !local.IsSealed || local.IsValueType || !local.Interfaces.Contains(input))
            throw new NotSupportedException("Unsupported Unix WaitSubsystem handle representation.");
        UnixWaits = new UnixWaitEntries(factory, single, many, delete, abandoned, lookup, local);
        ReachEntered(lookup);
        NoteReferencedType(local);
        ReachEntered(single);
        ReachEntered(many);
        ReachEntered(delete);
        ReachEntered(abandoned);
    }
}
