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
                UnsafeAccessorKind.StaticMethod or UnsafeAccessorKind.Field)) return null;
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
        bool isStatic = kind == UnsafeAccessorKind.StaticMethod;
        bool field = kind == UnsafeAccessorKind.Field;
        if (!constructor && name is ".ctor" or ".cctor") return null;
        string? marker = null;
        foreach (var handle in method.GetParameters())
        {
            var p = reader.GetParameter(handle);
            foreach (var ca in p.GetCustomAttributes())
            {
                var attr = reader.GetCustomAttribute(ca);
                if (!isAttribute(attr, "UnsafeAccessorTypeAttribute")) continue;
                if (p.SequenceNumber != 1 || marker != null || constructor) return null;
                // The existing enum-field path verifies custom modifiers as well.
                if (field && !FieldEnum(reader.GetBlobReader(method.Signature)).IsNil) return null;
                var data = reader.GetBlobReader(attr.Value);
                if (data.ReadUInt16() != 1) return null;
                marker = data.ReadSerializedString();
                if (string.IsNullOrEmpty(marker) || data.ReadUInt16() != 0 || data.RemainingBytes != 0) return null;
            }
        }
        var sig = reader.GetBlobReader(method.Signature);
        if (sig.ReadByte() != 0) return null;
        int count = sig.ReadCompressedInteger() - (constructor ? 0 : 1);
        if (count < 0 || count > sig.RemainingBytes || (field && count != 0)) return null;
        if (field && sig.ReadByte() != (byte)SignatureTypeCode.ByReference) return null;

        var identities = new Dictionary<(TModule, TypeDefinitionHandle), int>();
        var returnSig = sig;
        var ownerSig = sig;
        string? result = constructor ? ((byte)SignatureTypeCode.Void).ToString() : TypeKey(source, ref sig);
        if (result == null) return null;
        if (!constructor) ownerSig = sig;
        var code = (SignatureTypeCode)ownerSig.ReadByte();
        // A struct instance field requires an addressable receiver. Do not
        // accept a copy of the value, a byref to a class, or a named marker.
        bool valueReceiver = field && marker == null && code == SignatureTypeCode.ByReference;
        if (valueReceiver)
        {
            code = (SignatureTypeCode)ownerSig.ReadByte();
            if ((byte)code != (byte)SignatureTypeKind.ValueType) return null;
        }
        (TModule Module, TypeDefinitionHandle Type)? type;
        if (marker != null)
        {
            if (code != SignatureTypeCode.Object) return null;
            int comma = marker.IndexOf(',');
            type = comma < 0 ? findOwner(null, marker.TrimStart())
                : findOwner(marker[(comma + 1)..].Trim(), marker[..comma].TrimStart());
        }
        else if (code == SignatureTypeCode.Object && !constructor)
            type = findOwner("System.Private.CoreLib", "System.Object");
        else if ((byte)code == (byte)SignatureTypeKind.Class ||
            ((constructor || valueReceiver) && (byte)code == (byte)SignatureTypeKind.ValueType))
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
                if (!found.IsNil || (f.Attributes & (FieldAttributes.Static | FieldAttributes.HasFieldRVA | FieldAttributes.Literal)) != 0)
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
                (winner.Attributes & (MethodAttributes.Static | MethodAttributes.Abstract | MethodAttributes.PinvokeImpl |
                    MethodAttributes.Virtual)) != (isStatic ? MethodAttributes.Static : 0) ||
                (winner.ImplAttributes & (MethodImplAttributes.CodeTypeMask | MethodImplAttributes.ManagedMask |
                    MethodImplAttributes.InternalCall)) != MethodImplAttributes.IL) return null;
            found = selected;
        }
        return found.IsNil ? null : (owner.Module, found);

        MethodDefinitionHandle SelectMethod(bool precise, out bool ambiguous)
        {
            ambiguous = false;
            var ret = returnSig;
            var expectedReturn = precise && !constructor ? TypeKey(source, ref ret, true) : result;
            if (expectedReturn == null) return default;
            var parameters = ownerSig;
            var args = new string[count];
            for (int i = 0; i < count; ++i)
            {
                if (TypeKey(source, ref parameters, precise) is not { } arg) return default;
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
