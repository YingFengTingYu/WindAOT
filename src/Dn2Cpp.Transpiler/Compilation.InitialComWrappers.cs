using System.Reflection.Metadata;

namespace Dn2Cpp;

internal enum InitialIUnknownSlot { QueryInterface, AddRef, Release }

internal sealed partial class Compilation
{
    internal bool HasInitialIUnknownSlots;

    private sealed partial class ConstantEvaluator
    {
        internal bool RequiresCallbackPublication;

        private void RequireCallbackPublication()
        {
            // Only exact classes with precise first-use guards can carry a
            // preinitialized callback. Propagate this to readonly consumers.
            if (initializer?.DeclaringClass is not
                { IsBeforeFieldInit: false, GenericArity: 0, IsValueType: false, IsInterface: false })
                throw new NotSupportedException("unsupported callback publication trigger");
            RequiresCallbackPublication = true;
        }

        private ConstValue WritableTable(InitialFieldAddress address)
        {
            if (address.Field.DeclaringClass != initializer!.DeclaringClass
                || !Fields!.TryGetValue(address.Field, out var entry) || entry.Scalar.Struct is not { } table
                || !IsFunctionTable(table.Type))
                throw new NotSupportedException("expected a writable function pointer table");
            return ConstValue.Address(table);
        }

        // NativeAOT's ComWrappers.GetIUnknownImpl returns three actual entry
        // points. WindAOT supplies its own ABI-equivalent CCW functions. Preserve
        // the separate callback registration action at first use of the owner.
        private void InitializeIUnknown(MethodInfo caller, EntityHandle handle, ConstValue[] stack, ref int top)
        {
            if (compilation.ResolveMethodHandle(caller.Module, handle, caller.Context) is not
                { IsStatic: true, Name: "GetIUnknownImpl", Module.AssemblyName: "System.Private.CoreLib",
                    DeclaringClass.FullName: "System.Runtime.InteropServices.ComWrappers",
                    Signature.ReturnType.Primitive: PrimitiveTypeCode.Void, Signature.ParameterTypes.Length: 3 } method
                || method.Signature.ParameterTypes.Any(p => p is not
                    { Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.IntPtr })
                || compilation.BodyEntryInitializer(method) is not null
                || stack[top - 3].Member is not { } query || stack[top - 2].Member is not { } add
                || stack[top - 1].Member is not { } release || query.Value.Storage?.DeclaringClass != initializer!.DeclaringClass
                || query.Value != add.Value || query.Value != release.Value
                || query.Field == add.Field || add.Field == release.Field || query.Field == release.Field
                || !IsIUnknownSignature(query.Field, query: true) || !IsIUnknownSignature(add.Field, query: false)
                || !IsIUnknownSignature(release.Field, query: false))
                throw new NotSupportedException("unsupported IUnknown entries");

            RequireCallbackPublication();
            query.Value.Fields[query.Field] = ConstValue.Address(InitialIUnknownSlot.QueryInterface);
            add.Value.Fields[add.Field] = ConstValue.Address(InitialIUnknownSlot.AddRef);
            release.Value.Fields[release.Field] = ConstValue.Address(InitialIUnknownSlot.Release);
            top -= 3;
        }

        private static bool IsIUnknownSignature(FieldInfo field, bool query)
        {
            if (field.Type.FunctionSignature is not { Types: var types }
                || SlotConvention(field) is not (SlotAbi.MemberFunction or SlotAbi.Platform or SlotAbi.Stdcall)
                || types.Length != (query ? 4 : 2) || !IsVoidPointer(types[1]))
                return false;
            if (!query)
                return types[0].Primitive == PrimitiveTypeCode.UInt32;
            return types[0].Primitive == PrimitiveTypeCode.Int32
                && types[2] is { Kind: TypeKind.Pointer, Element.Class: { FullName: "System.Guid",
                    Module.AssemblyName: "System.Private.CoreLib" } }
                && types[3] is { Kind: TypeKind.Pointer, Element: { } result } && IsVoidPointer(result);

            static bool IsVoidPointer(TypeDesc t) => t is
                { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element.Primitive: PrimitiveTypeCode.Void };
        }
    }
}
