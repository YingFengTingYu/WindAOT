using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sig = System.Reflection.Metadata.SignatureTypeCode;

namespace WindAOT;

// Bind only the ABI surface we can check end to end. Read the raw Windows
// metadata before projections can rename interfaces, properties or types.
internal sealed class WindowsBindings(string? path)
{
    private const string Prefix = "windaot_winrt_call_";
    private const string Attribute = "WindAOT.Windows.WinRTMethodAttribute";
    private sealed record Import(string Interface, string Method, string[] Types);
    private sealed record Bound(Import Import, Guid Iid, int Slot);
    private readonly SortedDictionary<string, Import> pending = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, Bound> bindings = new(StringComparer.Ordinal);
    private string? hash;

    // The first element of each import signature is the native result type.
    private static readonly Dictionary<string, string[]> Builtins = new(StringComparer.Ordinal)
    {
        ["windaot_winrt_object"] = ["int32_t", "wchar_t*", "int32_t", "int32_t", "intptr_t*"],
        ["windaot_winrt_string"] = ["int32_t", "wchar_t*", "int32_t", "intptr_t*"],
        ["windaot_winrt_buffer"] = ["intptr_t", "intptr_t", "int32_t*"],
        ["windaot_winrt_delete"] = ["void", "intptr_t"],
        ["windaot_winrt_release"] = ["void", "intptr_t"],
        ["windaot_winrt_free_array"] = ["void", "intptr_t"],
        ["windaot_windows_size"] = ["int32_t", "int32_t*", "int32_t*"],
        ["windaot_windows_present"] = ["int32_t", "uint8_t*", "int32_t", "int32_t"]
    };

    internal string[] DirectPInvokes => Builtins.Keys.Concat(bindings.Keys).Select(k => "__Internal!" + k).ToArray();

    internal void Resolve(Inputs inputs)
    {
        foreach (var input in inputs.Libraries.Prepend(inputs.Main))
        {
            using var stream = File.OpenRead(input.File);
            using var image = new PEReader(stream);
            var md = image.GetMetadataReader();
            if (md.GetTableRowCount(TableIndex.ImplMap) != 0)
                ReadImports(md, input.File);
        }
        if (path == null)
        {
            if (pending.Count != 0)
                throw new ArgumentException("Use --winmd <path to the selected SDK's Windows.winmd> with WinRTMethod.");
            return;
        }
        using var file = File.OpenRead(path);
        hash = Convert.ToHexStringLower(SHA256.HashData(file));
        file.Position = 0;
        using var pe = new PEReader(file);
        var sdk = pe.GetMetadataReader(MetadataReaderOptions.None);
        if (!sdk.IsAssembly || !sdk.StringComparer.Equals(sdk.GetAssemblyDefinition().Name, "Windows") ||
            !sdk.MetadataVersion.StartsWith("WindowsRuntime ", StringComparison.Ordinal))
            throw new BadImageFormatException($"Expected SDK Windows.winmd in '{path}'.");
        var interfaces = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        var enums = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (var handle in sdk.TypeDefinitions)
        {
            var type = sdk.GetTypeDefinition(handle);
            const TypeAttributes flags = TypeAttributes.WindowsRuntime | TypeAttributes.Interface;
            if ((type.Attributes & flags) == flags && type.GetGenericParameters().Count == 0)
                interfaces.Add(sdk.GetString(type.Namespace) + "." + sdk.GetString(type.Name), type);
            else if ((type.Attributes & TypeAttributes.WindowsRuntime) != 0 && !type.BaseType.IsNil &&
                TypeName(sdk, type.BaseType) == "System.Enum")
                enums.Add(sdk.GetString(type.Namespace) + "." + sdk.GetString(type.Name), type);
        }
        foreach (var (symbol, import) in pending)
        {
            string name = $"{import.Interface}.{import.Method}";
            if (!interfaces.TryGetValue(import.Interface, out var type))
                throw new ArgumentException($"No non-generic WinRT interface '{import.Interface}' in '{path}'.");
            Guid iid = GetIid(sdk, type);
            int slot = 6; // IUnknown followed by IInspectable
            foreach (var handle in type.GetMethods())
            {
                var method = sdk.GetMethodDefinition(handle);
                if (AbiName(sdk, method) == import.Method)
                {
                    if (bindings.ContainsKey(symbol))
                        throw new ArgumentException($"Ambiguous WinRT method '{name}'.");
                    string[] expected = WinRTSignature(sdk, method, enums);
                    if (!expected.SequenceEqual(import.Types))
                        throw new ArgumentException($"WinRT ABI mismatch for {name}. Expected {Declaration(symbol, expected)}.");
                    bindings.Add(symbol, new(import, iid, slot));
                }
                ++slot;
            }
            if (!bindings.ContainsKey(symbol)) throw new ArgumentException($"No WinRT method '{name}' in '{path}'.");
        }
    }

    // 8.x winmd files can repeat the projected method name. The overload
    // attribute supplies the unique ABI name used in the SDK headers.
    private static string AbiName(MetadataReader md, MethodDefinition method)
    {
        foreach (var handle in method.GetCustomAttributes())
        {
            var attr = md.GetCustomAttribute(handle);
            if (!IsAttribute(md, attr, "Windows.Foundation.Metadata.OverloadAttribute")) continue;
            var value = md.GetBlobReader(attr.Value);
            if (value.ReadUInt16() != 1 || value.ReadSerializedString() is not { Length: > 0 } name ||
                value.ReadUInt16() != 0 || value.RemainingBytes != 0)
                throw new BadImageFormatException("Invalid WinRT overload name.");
            return name;
        }
        return md.GetString(method.Name);
    }

    private static bool IsAttribute(MetadataReader md, CustomAttribute attribute, string expected)
    {
        var owner = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            HandleKind.MethodDefinition => md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            _ => default
        };
        return TypeName(md, owner) == expected;
    }

    private static string? TypeName(MetadataReader md, EntityHandle owner)
    {
        if (owner.IsNil) return null;
        if (owner.Kind == HandleKind.TypeReference)
        {
            var type = md.GetTypeReference((TypeReferenceHandle)owner);
            return md.GetString(type.Namespace) + "." + md.GetString(type.Name);
        }
        if (owner.Kind != HandleKind.TypeDefinition) return null;
        var def = md.GetTypeDefinition((TypeDefinitionHandle)owner);
        return md.GetString(def.Namespace) + "." + md.GetString(def.Name);
    }

    private static Guid GetIid(MetadataReader md, TypeDefinition type)
    {
        foreach (var handle in type.GetCustomAttributes())
        {
            var attr = md.GetCustomAttribute(handle);
            if (!IsAttribute(md, attr, "Windows.Foundation.Metadata.GuidAttribute")) continue;
            var data = md.GetBlobReader(attr.Value);
            if (data.ReadUInt16() != 1) break;
            Guid iid = data.ReadGuid();
            if (iid != Guid.Empty && data.ReadUInt16() == 0 && data.RemainingBytes == 0) return iid;
            break;
        }
        throw new BadImageFormatException($"Missing or invalid WinRT IID on '{md.GetString(type.Name)}'.");
    }

    private void ReadImports(MetadataReader md, string file)
    {
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
            var import = method.GetImport();
            if (import.Module.IsNil || !md.StringComparer.Equals(md.GetModuleReference(import.Module).Name, "__Internal"))
                continue;
            string symbol = md.GetString(import.Name);
            if (!symbol.StartsWith("windaot_winrt_", StringComparison.Ordinal) &&
                !symbol.StartsWith("windaot_windows_", StringComparison.Ordinal)) continue;
            var invalid = new ArgumentException($"Invalid Windows ABI import '{symbol}' in '{file}'. " +
                "Use static Cdecl, ExactSpelling, PreserveSig and raw pointers.");
            if (import.Attributes != (MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionCDecl) ||
                (method.Attributes & MethodAttributes.Static) == 0 ||
                (method.ImplAttributes & MethodImplAttributes.PreserveSig) == 0 ||
                method.GetGenericParameters().Count != 0 ||
                md.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters().Count != 0 ||
                method.GetParameters().Any(p => !md.GetParameter(p).GetMarshallingDescriptor().IsNil))
                throw invalid;
            string[] types = ImportSignature(md.GetBlobReader(method.Signature));
            var attrs = method.GetCustomAttributes().Select(md.GetCustomAttribute)
                .Where(a => IsAttribute(md, a, Attribute)).ToArray();
            if (Builtins.TryGetValue(symbol, out var expected))
            {
                if (attrs.Length != 0 || !expected.SequenceEqual(types)) throw invalid;
                continue;
            }
            if (!symbol.StartsWith(Prefix, StringComparison.Ordinal) || symbol.Length == Prefix.Length ||
                symbol.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || attrs.Length != 1)
                throw invalid;
            var value = md.GetBlobReader(attrs[0].Value);
            if (value.ReadUInt16() != 1 || value.ReadSerializedString() is not { Length: > 0 } iface ||
                value.ReadSerializedString() is not { Length: > 0 } name ||
                value.ReadUInt16() != 0 || value.RemainingBytes != 0) throw invalid;
            if (pending.TryGetValue(symbol, out var previous) &&
                (previous.Interface != iface || previous.Method != name || !previous.Types.SequenceEqual(types)))
                throw new ArgumentException($"Conflicting Windows ABI imports for '{symbol}'.");
            pending[symbol] = new(iface, name, types);
        }
    }

    private static string[] ImportSignature(BlobReader blob)
    {
        if (blob.ReadSignatureHeader().RawValue != 0)
            throw new NotSupportedException("A WinRT import must be static and non-generic.");
        int count = blob.ReadCompressedInteger();
        if (count < 0 || count >= blob.RemainingBytes) throw new BadImageFormatException("Invalid WinRT parameter count.");
        var types = new string[count + 1];
        for (int i = 0; i <= count; ++i)
        {
            byte raw = blob.ReadByte();
            int depth = 0;
            while (i != 0 && raw == (byte)Sig.Pointer && depth < 2)
            {
                depth++;
                raw = blob.ReadByte();
            }
            types[i] = (Sig)raw switch
            {
                Sig.Void when i == 0 => "void",
                Sig.Char when depth == 1 => "wchar_t",
                Sig.IntPtr => "intptr_t",
                _ => Scalar(raw, i)
            };
            types[i] += new string('*', depth);
        }
        if (blob.RemainingBytes != 0) throw new BadImageFormatException("Trailing data in Windows ABI signature.");
        return types;
    }

    private static string Scalar(byte raw, int position) => (Sig)raw switch
    {
        Sig.SByte => "int8_t", Sig.Byte => "uint8_t",
        Sig.Int16 => "int16_t", Sig.UInt16 => "uint16_t",
        Sig.Int32 => "int32_t", Sig.UInt32 => "uint32_t",
        Sig.Int64 => "int64_t", Sig.UInt64 => "uint64_t",
        Sig.Single => "float", Sig.Double => "double",
        _ => throw new NotSupportedException($"Unsupported Windows ABI type 0x{raw:X2} at parameter {position}.")
    };

    private static string EnumType(MetadataReader md, EntityHandle token, Dictionary<string, TypeDefinition> enums)
    {
        string? name = TypeName(md, token);
        if (name != null && enums.TryGetValue(name, out var type))
            foreach (var h in type.GetFields())
            {
                var field = md.GetFieldDefinition(h);
                if ((field.Attributes & FieldAttributes.Static) != 0 || !md.StringComparer.Equals(field.Name, "value__"))
                    continue;
                var signature = md.GetBlobReader(field.Signature);
                if (signature.ReadSignatureHeader().Kind != SignatureKind.Field || signature.RemainingBytes != 1)
                    break;
                byte raw = signature.ReadByte();
                if (raw is (byte)Sig.Int32 or (byte)Sig.UInt32) return Scalar(raw, 0);
            }
        throw new NotSupportedException($"Expected a WinRT Int32 or UInt32 enum, found '{name}'.");
    }

    // WinMD encodes the last [out, retval] as a return type and omits
    // every array count. Restore both before comparing the raw Cdecl import.
    private static string[] WinRTSignature(MetadataReader md, MethodDefinition method,
        Dictionary<string, TypeDefinition> enums)
    {
        var blob = md.GetBlobReader(method.Signature);
        if (blob.ReadSignatureHeader().RawValue != 0x20)
            throw new NotSupportedException("A WinRT method must be a non-generic instance method.");
        int count = blob.ReadCompressedInteger();
        if (count < 0 || count >= blob.RemainingBytes) throw new BadImageFormatException("Invalid WinRT parameter count.");
        var args = new List<string> { "int32_t", "intptr_t" };
        var result = new List<string>();
        for (int i = 0; i <= count; i++)
        {
            byte raw = blob.ReadByte();
            if (i == 0 && raw == (byte)Sig.Void) continue;
            bool byref = i != 0 && raw == (byte)Sig.ByReference;
            if (byref) raw = blob.ReadByte();
            bool array = raw == (byte)Sig.SZArray;
            if (array) raw = blob.ReadByte();
            string element;
            if (raw == (byte)SignatureTypeKind.Class)
            {
                blob.ReadTypeHandle();
                element = "intptr_t";
            }
            else if (raw == (byte)SignatureTypeKind.ValueType)
                element = EnumType(md, blob.ReadTypeHandle(), enums);
            else
                element = (Sig)raw switch
                {
                    Sig.Boolean => "uint8_t",
                    Sig.Char => "uint16_t",
                    Sig.String or Sig.Object => "intptr_t",
                    _ => Scalar(raw, i)
                };
            var target = i == 0 ? result : args;
            bool output = i == 0 || byref;
            if (array)
            {
                // PassArray and FillArray both borrow the caller's buffer.
                // ReceiveArray transfers an allocated buffer and its count.
                target.Add(output ? "uint32_t*" : "uint32_t");
                element += "*";
            }
            target.Add(output ? element + "*" : element);
        }
        if (blob.RemainingBytes != 0) throw new BadImageFormatException("Trailing data in WinRT method signature.");
        args.AddRange(result);
        return args.ToArray();
    }

    internal void Describe(Utf8JsonWriter json)
    {
        if (hash == null) return;
        json.WriteString("winmdSha256", hash);
        json.WriteStartArray("bindings");
        foreach (var (symbol, binding) in bindings)
        {
            json.WriteStartObject();
            json.WriteString("entry", symbol);
            json.WriteString("interface", binding.Import.Interface);
            json.WriteString("method", binding.Import.Method);
            json.WriteString("iid", binding.Iid);
            json.WriteNumber("slot", binding.Slot);
            json.WriteString("declaration", Declaration(symbol, binding.Import.Types));
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    private static string Declaration(string symbol, string[] types) =>
        $"{types[0]} __cdecl {symbol}({string.Join(", ", types.Skip(1).Select((t, i) => t + " p" + i))})";

    internal void Emit(string destination)
    {
        using var writer = new StreamWriter(destination, false, new UTF8Encoding(false));
        writer.WriteLine("#include <windows.h>\n#include <stdint.h>\n#include <wrl/client.h>");
        foreach (var (symbol, binding) in bindings)
        {
            string[] types = binding.Import.Types;
            var id = binding.Iid.ToString("N");
            string bytes = string.Join(", ", Enumerable.Range(0, 8).Select(i => "0x" + id.Substring(16 + i * 2, 2)));
            string args = string.Concat(types.Skip(2).Select((_, i) => ", p" + (i + 1)));
            writer.WriteLine($$"""

                extern "C" {{Declaration(symbol, types)}}
                {
                    if (!p0) return E_POINTER;
                    static const GUID iid = {0x{{id[..8]}}, 0x{{id[8..12]}}, 0x{{id[12..16]}}, { {{bytes}} } };
                    Microsoft::WRL::ComPtr<IUnknown> value;
                    HRESULT hr = reinterpret_cast<IUnknown*>(p0)->QueryInterface(iid, reinterpret_cast<void**>(value.GetAddressOf()));
                    if (FAILED(hr)) return hr;
                    typedef HRESULT (STDMETHODCALLTYPE *Method)(IUnknown*{{string.Concat(types.Skip(2).Select(t => ", " + t))}});
                    Method* table = *reinterpret_cast<Method**>(value.Get());
                    return table[{{binding.Slot}}](value.Get(){{args}});
                }
                """);
        }
    }
}
