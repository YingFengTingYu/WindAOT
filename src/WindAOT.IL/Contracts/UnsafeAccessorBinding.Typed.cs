using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;

namespace Dn2Cpp;

internal static partial class UnsafeAccessorBinding
{
    // ILDiet and the compiler must select the same member before either removes
    // metadata. Resolve every named type in the signature through its assembly,
    // including type forwarders and constructed field types.
    private static (TModule Module, EntityHandle Member)? BindTyped<TModule>(
        TModule source, MethodDefinition method, Func<TModule, MetadataReader> read,
        Func<TModule, EntityHandle, bool, (TModule Module, TypeDefinitionHandle Type)?> resolve,
        Func<TModule, TypeDefinitionHandle, TypeShape> shape,
        Func<string?, string, (TModule Module, TypeDefinitionHandle Type)?> findOwner,
        Func<CustomAttribute, string, bool> isAttribute)
        where TModule : class
    {
        var reader = read(source);
        UnsafeAccessorKind? kind = null;
        string? name = null;
        foreach (var handle in method.GetCustomAttributes())
        {
            var attr = reader.GetCustomAttribute(handle);
            if (!isAttribute(attr, "UnsafeAccessorAttribute")) continue;
            var data = reader.GetBlobReader(attr.Value);
            if (kind != null || data.ReadUInt16() != 1) return null;
            kind = (UnsafeAccessorKind)data.ReadInt32();
            if (kind is not (UnsafeAccessorKind.Constructor or UnsafeAccessorKind.Method or
                UnsafeAccessorKind.StaticMethod or UnsafeAccessorKind.Field or UnsafeAccessorKind.StaticField)) return null;
            int named = data.ReadUInt16();
            if (named == 0)
                name = kind == UnsafeAccessorKind.Constructor ? ".ctor" : reader.GetString(method.Name);
            else if (named == 1 && kind != UnsafeAccessorKind.Constructor
                && data.ReadByte() == 0x54 && data.ReadByte() == (byte)SignatureTypeCode.String
                && data.ReadSerializedString() == "Name")
                name = data.ReadSerializedString();
            else return null;
            if (string.IsNullOrEmpty(name) || data.RemainingBytes != 0) return null;
        }
        if (kind == null || name == null) return null;
        bool constructor = kind == UnsafeAccessorKind.Constructor;
        bool isStatic = kind is UnsafeAccessorKind.StaticMethod or UnsafeAccessorKind.StaticField;
        bool field = kind is UnsafeAccessorKind.Field or UnsafeAccessorKind.StaticField;
        if (!constructor && name is ".ctor" or ".cctor") return null;
        // Parameter metadata uses slot 0 for the return (the constructed type
        // for a .ctor). Other slots are independent, including the receiver.
        var sig = reader.GetBlobReader(method.Signature);
        if (sig.ReadByte() != 0) return null;
        int parameterCount = sig.ReadCompressedInteger();
        int count = parameterCount - (constructor ? 0 : 1);
        if (count < 0 || count > sig.RemainingBytes || (field && count != 0)) return null;
        Dictionary<int, TypeName>? markers = null;
        foreach (var handle in method.GetParameters())
        {
            var p = reader.GetParameter(handle);
            foreach (var ca in p.GetCustomAttributes())
            {
                var attr = reader.GetCustomAttribute(ca);
                if (!isAttribute(attr, "UnsafeAccessorTypeAttribute")) continue;
                // A marked byref return is not a supported replacement.
                if (p.SequenceNumber > parameterCount || (field && p.SequenceNumber == 0)) return null;
                // The existing enum-field path verifies custom modifiers as well.
                if (kind == UnsafeAccessorKind.Field && !FieldEnum(reader.GetBlobReader(method.Signature)).IsNil) return null;
                var data = reader.GetBlobReader(attr.Value);
                if (data.ReadUInt16() != 1) return null;
                if (data.ReadSerializedString() is not { } text || data.ReadUInt16() != 0 || data.RemainingBytes != 0
                    || !TypeName.TryParse(text, out var parsed) || !(markers ??= []).TryAdd(p.SequenceNumber, parsed))
                    return null;
            }
        }
        if (field && sig.ReadByte() != (byte)SignatureTypeCode.ByReference) return null;

        var identities = new Dictionary<(TModule, TypeDefinitionHandle), int>();
        var returnSig = sig;
        var ownerSig = sig;
        var marker = markers?.GetValueOrDefault(constructor ? 0 : 1);
        string? result = constructor ? ((byte)SignatureTypeCode.Void).ToString() : DeclarationKey(ref sig, 0, false);
        if (result == null) return null;
        if (!constructor) ownerSig = sig;
        var code = (SignatureTypeCode)ownerSig.ReadByte();
        // An instance field on a struct requires a byref receiver. A static
        // field only uses the first parameter to identify its declaring type.
        bool byRefReceiver = field && marker == null && code == SignatureTypeCode.ByReference;
        if (byRefReceiver)
        {
            code = (SignatureTypeCode)ownerSig.ReadByte();
            if (!isStatic && (byte)code != (byte)SignatureTypeKind.ValueType) return null;
        }
        (TModule Module, TypeDefinitionHandle Type)? type;
        if (marker != null)
        {
            if (code != SignatureTypeCode.Object || !marker.IsSimple) return null;
            type = findOwner(marker.AssemblyName?.FullName, marker.FullName);
        }
        else if (code == SignatureTypeCode.Object && !constructor)
            type = findOwner("System.Private.CoreLib", "System.Object");
        else if ((byte)code == (byte)SignatureTypeKind.Class ||
            ((constructor || byRefReceiver || kind == UnsafeAccessorKind.StaticField) && (byte)code == (byte)SignatureTypeKind.ValueType))
            type = resolve(source, ownerSig.ReadTypeHandle(), true);
        else return null;
        var expected = (byte)code == (byte)SignatureTypeKind.ValueType ? TypeShape.Value : TypeShape.Reference;
        if (type is not { } owner || shape(owner.Module, owner.Type) != expected) return null;
        var target = read(owner.Module);
        var definition = target.GetTypeDefinition(owner.Type);
        if (definition.GetGenericParameters().Count != 0 || (definition.Attributes & TypeAttributes.Interface) != 0 ||
            (constructor && (definition.Attributes & TypeAttributes.Abstract) != 0)) return null;
        EntityHandle found = default;
        if (field)
        {
            if (ownerSig.RemainingBytes != 0) return null;
            foreach (var token in definition.GetFields())
            {
                var f = target.GetFieldDefinition(token);
                if (!target.StringComparer.Equals(f.Name, name)) continue;
                if (!found.IsNil || (f.Attributes & (FieldAttributes.Static | FieldAttributes.HasFieldRVA | FieldAttributes.Literal))
                    != (isStatic ? FieldAttributes.Static : 0))
                    return null;
                var candidate = target.GetBlobReader(f.Signature);
                if (candidate.ReadByte() != (byte)SignatureKind.Field ||
                    TypeKey(owner.Module, ref candidate) != result || candidate.RemainingBytes != 0) return null;
                found = token;
            }
        }
        else
        {
            // UnsafeAccessor compares methods without modreq/modopt first (notably
            // the IsExternalInit return modifier). Only a tie needs exact modifiers.
            var selected = SelectMethod(false, out bool ambiguous);
            if (ambiguous) selected = SelectMethod(true, out _);
            if (selected.IsNil) return null;
            // Validate the winner after overload resolution. An unavailable body
            // must not cause another overload to be called instead.
            var winner = target.GetMethodDefinition(selected);
            if (constructor && (winner.Attributes & (MethodAttributes.SpecialName | MethodAttributes.RTSpecialName))
                != (MethodAttributes.SpecialName | MethodAttributes.RTSpecialName)) return null;
            if (winner.RelativeVirtualAddress == 0 ||
                (winner.Attributes & (MethodAttributes.Static | MethodAttributes.Abstract | MethodAttributes.PinvokeImpl)) !=
                    (isStatic ? MethodAttributes.Static : 0) ||
                ((isStatic || constructor) && (winner.Attributes & MethodAttributes.Virtual) != 0) ||
                (winner.ImplAttributes & (MethodImplAttributes.CodeTypeMask | MethodImplAttributes.ManagedMask |
                    MethodImplAttributes.InternalCall)) != MethodImplAttributes.IL) return null;
            found = selected;
        }
        return found.IsNil ? null : (owner.Module, found);

        MethodDefinitionHandle SelectMethod(bool precise, out bool ambiguous)
        {
            ambiguous = false;
            var ret = returnSig;
            var expectedReturn = precise && !constructor ? DeclarationKey(ref ret, 0, true) : result;
            if (expectedReturn == null) return default;
            var parameters = ownerSig;
            var args = new string[count];
            for (int i = 0; i < count; ++i)
            {
                if (DeclarationKey(ref parameters, i + (constructor ? 1 : 2), precise) is not { } arg) return default;
                args[i] = arg;
            }
            if (parameters.RemainingBytes != 0) return default;
            MethodDefinitionHandle match = default;
            foreach (var token in definition.GetMethods())
            {
                var m = target.GetMethodDefinition(token);
                if (!target.StringComparer.Equals(m.Name, name) || m.GetGenericParameters().Count != 0) continue;
                var candidate = target.GetBlobReader(m.Signature);
                if (candidate.ReadByte() != (isStatic ? 0 : 0x20) || candidate.ReadCompressedInteger() != count ||
                    TypeKey(owner.Module, ref candidate, precise) != expectedReturn) continue;
                int i = 0;
                while (i < count && TypeKey(owner.Module, ref candidate, precise) == args[i]) ++i;
                if (i != count || candidate.RemainingBytes != 0) continue;
                if (!match.IsNil)
                {
                    ambiguous = true;
                    return default;
                }
                match = token;
            }
            return match;
        }

        string? DeclarationKey(ref BlobReader blob, int index, bool precise)
        {
            if (markers == null || !markers.TryGetValue(index, out var replacement))
                return TypeKey(source, ref blob, precise);
            // Only replace an object slot with a reference. A mismatched
            // marker must not fall back to the physical object overload.
            if (blob.ReadByte() != (byte)SignatureTypeCode.Object) return null;
            return MarkerKey(replacement, 0);
        }

        // Use the same scoped definitions and signature keys as the target
        // method. Resolve each generic argument in its own assembly scope.
        string? MarkerKey(TypeName name, int depth)
        {
            if (depth > 32) return null;
            if (name.IsSZArray)
                return MarkerKey(name.GetElementType(), depth + 1) is { } item
                    ? $"{(byte)SignatureTypeCode.SZArray}({item})" : null;
            if (!name.IsSimple && !name.IsConstructedGenericType) return null;
            string fullName = name.IsConstructedGenericType ? name.GetGenericTypeDefinition().FullName : name.FullName;
            if (findOwner(name.AssemblyName?.FullName, fullName) is not { } named) return null;
            var rr = read(named.Module);
            var args = name.IsConstructedGenericType ? name.GetGenericArguments() : [];
            if (rr.GetTypeDefinition(named.Type).GetGenericParameters().Count != args.Length) return null;
            bool reference = shape(named.Module, named.Type) == TypeShape.Reference;
            if (depth == 0 && !reference) return null;
            if (rr.StringComparer.Equals(rr.GetAssemblyDefinition().Name, "System.Private.CoreLib")
                && CoreIntrinsicTypeMaps.WellKnownPrimitiveCode(fullName) is { } primitive)
                return ((byte)primitive).ToString();
            var tag = reference ? SignatureTypeKind.Class : SignatureTypeKind.ValueType;
            string key = $"{(byte)tag}:{Identity(named)}";
            if (args.Length == 0) return key;
            var parameters = new string[args.Length];
            for (int i = 0; i < args.Length; ++i)
            {
                if (MarkerKey(args[i], depth + 1) is not { } arg) return null;
                parameters[i] = arg;
            }
            return key + "<" + string.Join(",", parameters) + ">";
        }

        int Identity((TModule Module, TypeDefinitionHandle Type) named)
        {
            if (!identities.TryGetValue(named, out int id)) identities.Add(named, id = identities.Count);
            return id;
        }

        string? TypeKey(TModule module, ref BlobReader blob, bool precise = false, int depth = 0)
        {
            if (depth > 32) return null;
            byte tag = blob.ReadByte();
            switch ((SignatureTypeCode)tag)
            {
                case >= SignatureTypeCode.Void and <= SignatureTypeCode.String:
                case SignatureTypeCode.IntPtr or SignatureTypeCode.UIntPtr or SignatureTypeCode.Object:
                    return tag.ToString();
                case SignatureTypeCode.SZArray or SignatureTypeCode.ByReference or SignatureTypeCode.Pointer:
                    return TypeKey(module, ref blob, precise, depth + 1) is { } element ? $"{tag}({element})" : null;
                case SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier when !field:
                    var modifier = blob.ReadTypeHandle();
                    if (modifier.IsNil || TypeKey(module, ref blob, precise, depth + 1) is not { } inner) return null;
                    if (!precise) return inner;
                    return resolve(module, modifier, true) is { } modifierType
                        ? $"{tag}:{Identity(modifierType)}({inner})" : null;
                case (SignatureTypeCode)SignatureTypeKind.Class or (SignatureTypeCode)SignatureTypeKind.ValueType:
                    if (resolve(module, blob.ReadTypeHandle(), true) is not { } named) return null;
                    return $"{tag}:{Identity(named)}";
                case SignatureTypeCode.GenericTypeInstance:
                    if (TypeKey(module, ref blob, precise, depth + 1) is not { } generic) return null;
                    int arity = blob.ReadCompressedInteger();
                    if (arity < 1 || arity > blob.RemainingBytes) return null;
                    var parameters = new string[arity];
                    for (int i = 0; i < arity; ++i)
                    {
                        if (TypeKey(module, ref blob, precise, depth + 1) is not { } param) return null;
                        parameters[i] = param;
                    }
                    return generic + "<" + string.Join(",", parameters) + ">";
                default:
                    return null;
            }
        }
    }
}
