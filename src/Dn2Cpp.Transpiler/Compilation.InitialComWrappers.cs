using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal enum InitialIUnknownSlot { QueryInterface, AddRef, Release }

internal sealed partial class Compilation
{
    internal bool HasInitialIUnknownSlots;

    private sealed partial class ConstantEvaluator
    {
        internal bool RequiresCallbackPublication;

        // The ComInterfaceEntryArrayValue shape contains only sequential,
        // system-defined entries. Keep their IID and vtable fields typed so
        // the target C++ layout supplies alignment, byte order and pointer size.
        private static bool IsComEntryTable(ClassInfo type) =>
            type is { IsValueType: true, GenericArity: 0, IsAutoLayout: false, IsExplicitLayout: false,
                LayoutPack: 0, LayoutSize: 0, InlineArrayLength: 0 }
            && type.Fields.Any(f => !f.IsStatic) && type.Fields.All(f => f.IsStatic || IsEntry(f.Type));

        private static bool IsEntry(TypeDesc type) => type.Class is
            { IsValueType: true, Module.AssemblyName: "System.Private.CoreLib", GenericArity: 0 } entry
            && ReflectionTypeName(entry) == "System.Runtime.InteropServices.ComWrappers+ComInterfaceEntry";

        private ConstValue NewGuid(MethodInfo method, ConstValue[] stack, ref int top, int depth)
        {
            var signature = method.Signature;
            if (top < 11 || signature.ParameterTypes.Length != 11
                || signature.ParameterTypes.Any(t => t.Kind != TypeKind.Primitive)
                || signature.ParameterTypes[0].Primitive is not (PrimitiveTypeCode.Int32 or PrimitiveTypeCode.UInt32)
                || signature.ParameterTypes[1].Primitive is not (PrimitiveTypeCode.Int16 or PrimitiveTypeCode.UInt16)
                || signature.ParameterTypes[2].Primitive != signature.ParameterTypes[1].Primitive
                || signature.ParameterTypes.Skip(3).Any(t => t.Primitive != PrimitiveTypeCode.Byte)
                || PayloadSize(TypeDesc.MakeClass(method.DeclaringClass)) != 16)
                throw new NotSupportedException("unsupported Guid constructor");
            // Interpret the actual constructor IL, including all narrowing
            // operations, without depending on the compiler's Guid layout.
            var result = new InitialStruct(method.DeclaringClass);
            var args = new ConstValue[12];
            args[0] = ConstValue.Address(result);
            top -= 11;
            Array.Copy(stack, top, args, 1, 11);
            NoteHelper(method);
            // The constructor receives the temporary's address for this call
            // only, just like an already resolved unboxed instance method.
            Execute(method, args, depth + 1, resolvedCall: true);
            return ConstValue.Value(result);
        }

        private void StoreEntryField(MethodInfo caller, Instruction op, InitialMember member, ConstValue value)
        {
            var handle = SRME.EntityHandle(op.Token);
            if (!IsEntry(member.Field.Type) || member.Value.Storage?.DeclaringClass != initializer!.DeclaringClass
                || handle.Kind != HandleKind.MemberReference
                || compilation.ResolveFieldToken(caller, handle, out _) is not { IsStatic: false } field
                || field.DeclaringClass != member.Field.Type.Class)
                throw new NotSupportedException("expected a static table of COM interface entries");
            if (field.Name == "IID" && field.Type.Class is { FullName: "System.Guid",
                    Module.AssemblyName: "System.Private.CoreLib" } guid
                && value is { Kind: StackKind.Struct, Struct: { } id } && id.Type == guid)
                value = CopyValue(id);
            else if (field.Name != "Vtable" || field.Type.Primitive != PrimitiveTypeCode.IntPtr
                || value.FieldAddress is not { Native: true, Field: { } source }
                || (source.Attributes & FieldAttributes.InitOnly) == 0 || source.Type.Class is not { } table
                || !IsFunctionTable(table) || source.DeclaringClass == initializer.DeclaringClass)
                throw new NotSupportedException("expected a Guid or a readonly static function table address");

            // Replace the nested value instead of modifying any prior copy.
            var entry = new InitialStruct(field.DeclaringClass);
            if (member.Value.Fields.TryGetValue(member.Field, out var prior))
                entry.Fields = new(prior.Struct!.Fields);
            entry.Fields[field] = value;
            member.Value.Fields[member.Field] = ConstValue.Value(entry);
        }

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
