using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // Older compilers may ignore an unknown attribute and silently use the C ABI.
    private const string AppleSwiftCryptoPreamble = """
        #if !defined(__has_attribute)
        #error "Apple cryptography requires a compiler with Swift calling convention support"
        #elif !__has_attribute(swiftcall) || !__has_attribute(swift_context) || !__has_attribute(swift_error_result)
        #error "Apple cryptography requires swiftcall, swift_context and swift_error_result"
        #endif
        extern "C" void swift_errorRelease(void*) noexcept;
        """;

    // Only the selected framework's Apple crypto PAL uses these private contracts.
    private static bool IsApplePrimitiveImport(MethodInfo method, PInvokeInfo import) =>
        method.Module is { IsTargetFramework: true, AssemblyName: "System.Security.Cryptography" }
        && import.ModuleName is "libSystem.Security.Cryptography.Native.Apple" or "System.Security.Cryptography.Native.Apple"
        && import.EntryPoint.StartsWith("AppleCryptoNative_", StringComparison.Ordinal);

    private static string? AppleHmacCompletion(MethodInfo method, PInvokeInfo import,
        string alias, string ret, string[] ps)
    {
        // .NET 11's LibraryImport passes the already validated span length.
        // The two C exports in pal_hmac.h take just the context and output.
        if (import.EntryPoint is not ("AppleCryptoNative_HmacFinal" or "AppleCryptoNative_HmacCurrent"))
            return null;
        if (!import.PreserveSig || method.Module.Reader.GetAssemblyDefinition().Version.Major != 11 ||
            ret != "int32_t" || ps is not ["intptr_t", "void*", "int32_t"])
            throw new NotSupportedException($"Unsupported Apple HMAC ABI for {import.EntryPoint}.");
        return EmitPInvokeDecl(import, alias + "_pal", ret, ["void*", "void*"]) + "\n"
            + $"inline int32_t {alias}(intptr_t ctx, void* output, int32_t length) {{\n"
            + $"    return length > 0 ? {alias}_pal(reinterpret_cast<void*>(ctx), output) : 0;\n}}";
    }

    private static bool HasSwiftCallingConvention(MethodInfo method)
    {
        var module = method.Module;
        var reader = module.Reader;
        foreach (var handle in reader.GetMethodDefinition(method.Handle).GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (Compilation.AttributeTypeName(reader, attribute) != "System.Runtime.InteropServices.UnmanagedCallConvAttribute")
                continue;
            foreach (var argument in attribute.DecodeValue(module.Owner.AttrProvider).NamedArguments)
                if (argument.Name == "CallConvs" && argument.Value is ImmutableArray<CustomAttributeTypedArgument<TypeDesc>> types)
                    foreach (var item in types)
                        if (item.Value is TypeDesc marker && (marker.Class?.FullName ?? marker.ExternalName)
                            == "System.Runtime.CompilerServices.CallConvSwift")
                            return true;
        }
        return false;
    }

    // Keep the .NET 11 private Swift exports in sync with pal_swiftbindings.h.
    // An absent convention attribute must not silently turn these into C calls.
    private static bool IsSwiftCryptoImport(MethodInfo method, PInvokeInfo import, string ret, string[] ps)
    {
        bool declared = HasSwiftCallingConvention(method);
        bool? matches = import.EntryPoint["AppleCryptoNative_".Length..] switch
        {
            "DigestCreate" => ret == "intptr_t" && ps is ["int32_t", "void*"],
            "DigestFree" or "X25519FreeKey" => ret == "void" && ps is ["intptr_t"],
            "DigestClone" => ret == "intptr_t" && ps is ["intptr_t"],
            "DigestReset" => ret == "int32_t" && ps is ["intptr_t"],
            "DigestUpdate" or "DigestCurrent" or "DigestFinal" or "X25519ExportPublicKey" or
                "X25519ExportPrivateKey" => ret == "int32_t" && ps is ["intptr_t", "void*", "int32_t"],
            "DigestOneShot" => ret == "int32_t" && ps is ["int32_t", "void*", "int32_t", "void*", "int32_t", "void*"],
            "HKDFExpand" or "HKDFExtract" => ret == "int32_t" &&
                ps is ["int32_t", "void*", "int32_t", "void*", "int32_t", "void*", "int32_t"],
            "HKDFDeriveKey" => ret == "int32_t" &&
                ps is ["int32_t", "void*", "int32_t", "void*", "int32_t", "void*", "int32_t", "void*", "int32_t"],
            "X25519GenerateKey" => ret == "intptr_t" && ps is [],
            "X25519ImportPublicKey" or "X25519ImportPrivateKey" => ret == "intptr_t" && ps is ["void*", "int32_t"],
            "X25519DeriveRawSecretAgreement" => ret == "int32_t" && ps is ["intptr_t", "intptr_t", "void*", "int32_t"],
            "X25519DeriveRawSecretAgreementWithBytes" => ret == "int32_t" &&
                ps is ["intptr_t", "void*", "int32_t", "void*", "int32_t"],
            // Structs, error registers and Swift Bool are checked when emitting the adapter.
            "EccExportPublicKeyFromPrivateKey" or "IsAuthenticationFailure" or
                "AesKeyWrapEncrypt" or "AesKeyWrapDecrypt" or "AesGcmEncrypt" or "AesGcmDecrypt" or
                "ChaCha20Poly1305Encrypt" or "ChaCha20Poly1305Decrypt" => true,
            _ => null
        };
        if (matches is null && !declared && !IsSwiftErrorPointer(method.Signature.ParameterTypes.LastOrDefault()))
            return false;
        if (!declared || matches != true || method.Module.Reader.GetAssemblyDefinition().Version.Major != 11)
            throw new NotSupportedException($"Unsupported Apple Swift crypto ABI for {import.EntryPoint}.");
        return true;
    }

    private static bool IsSwiftErrorPointer(TypeDesc? type) => type is
        { Kind: TypeKind.Pointer, Element.Class.FullName: "System.Runtime.InteropServices.Swift.SwiftError" };

    private string EmitAppleSwiftCryptoImport(MethodInfo method, PInvokeInfo import, string alias, string ret, string[] ps)
    {
        string symbol = import.EntryPoint;
        var types = method.Signature.ParameterTypes;
        NotSupportedException Unsupported() => new($"Unsupported Apple Swift crypto ABI for {symbol}.");
        if (!IsBareCIdentifier(symbol) || !import.PreserveSig || ps.Length != types.Length)
            throw Unsupported();
        bool Buffer(int index, bool writable) =>
            types[index].Class is { Context.TypeArgs: [{ Primitive: PrimitiveTypeCode.Byte }] } buffer &&
            _c.GenericDefFullName(buffer) == (writable ? "Swift.Runtime.UnsafeMutableBufferPointer" : "Swift.Runtime.UnsafeBufferPointer");
        string Declare(string result, string name, string args) =>
            $"extern \"C\" __attribute__((swiftcall)) {result} {name}({args}) DN2CPP_PINVOKE_ASM(\"{symbol}\");";
        string raw = alias + "_swift";
        if (symbol == "AppleCryptoNative_IsAuthenticationFailure")
        {
            // The framework's AEAD decrypt path consumes the owned Error here,
            // after clearing the destination and before throwing the managed error.
            if (ret != "uint8_t" || ps is not ["void*"]) throw Unsupported();
            return Declare("bool", raw, "void*") + "\n"
                + $"inline uint8_t {alias}(void* error) {{\n"
                + $"    bool mismatch = {raw}(error);\n"
                + "    swift_errorRelease(error);\n    return mismatch;\n}";
        }

        bool wrap = symbol is "AppleCryptoNative_AesKeyWrapEncrypt" or "AppleCryptoNative_AesKeyWrapDecrypt";
        bool encrypt = symbol is "AppleCryptoNative_AesGcmEncrypt" or "AppleCryptoNative_ChaCha20Poly1305Encrypt";
        bool decrypt = symbol is "AppleCryptoNative_AesGcmDecrypt" or "AppleCryptoNative_ChaCha20Poly1305Decrypt";
        bool swiftError = IsSwiftErrorPointer(types.LastOrDefault());
        if (!wrap && !encrypt && !decrypt)
        {
            if (swiftError) throw Unsupported();
            if (symbol == "AppleCryptoNative_EccExportPublicKeyFromPrivateKey" &&
                (ret != "int32_t" || ps is not ["int32_t", _, _] || !Buffer(1, false) || !Buffer(2, true)))
                throw Unsupported();
            return Declare(ret, alias, string.Join(", ", ps));
        }

        if (!swiftError || ps[^1] != "void*" || ps.Length != (wrap ? 4 : 7) || ret != (wrap ? "int32_t" : "void"))
            throw Unsupported();
        int buffers = ps.Length - 1;
        for (int i = 0; i < buffers; ++i)
        {
            bool writable = wrap ? i == 2 : i == 4 || (encrypt && i == 3);
            if (!Buffer(i, writable)) throw Unsupported();
        }

        // Swift throws uses a dedicated error register. Clang requires a context
        // immediately before it, even for a free function. Never pass the out
        // pointer as an ordinary seventh argument or read an uninitialized error.
        string parameters = string.Join(", ", ps.Select((p, i) => $"{p} a{i}"));
        string swift = string.Join(", ", ps.Take(buffers))
            + ", void* __attribute__((swift_context)), void** __attribute__((swift_error_result))";
        string args = string.Join(", ", Enumerable.Range(0, buffers).Select(i => $"a{i}"));
        return Declare(ret, raw, swift) + "\n"
            + $"inline {ret} {alias}({parameters}) {{\n"
            + "    void* error = nullptr;\n"
            + $"    {(wrap ? "int32_t written = " : "")}{raw}({args}, nullptr, &error);\n"
            // Encryption and key wrap only test SwiftError.Value for null. Give
            // these private wrappers a stable failure marker instead of leaking
            // an error object or returning a pointer to a released object.
            + (decrypt ? "" :
                "    if (error) { swift_errorRelease(error); static char failed; error = &failed; }\n")
            + $"    std::memcpy(a{buffers}, &error, sizeof(error));\n"
            + (wrap ? "    return error ? 0 : written;\n" : "")
            + "}";
    }
}
