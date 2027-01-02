using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Dn2Cpp;

internal sealed partial class SecurityOverlay
{
    // Retain the stock X509Certificate(2), loader, extension methods, key
    // matching, policy and collection logic. The 8.x SDK has no CERT_CONTEXT.
    // Construct the internal PAL only from the portable DER representation,
    // and reject any routes which would consume or hand out an OS handle.
    private static void PatchAppCertificates(ModuleDefinition m, ModuleDefinition adapter)
    {
        const string span = "System.ReadOnlySpan`1<System.Byte>";
        const string password = "Microsoft.Win32.SafeHandles.SafePasswordHandle";
        const string flags = X509 + "X509KeyStorageFlags";
        const string iPal = X509 + "ICertificatePal";
        const string app = "WindAOT.Security.AppCertificate";
        var impl = Type(adapter, app);
        var pal = Type(m, X509 + "CertificatePal");
        var loader = Type(m, X509 + "X509CertificateLoader");
        var x509 = Type(m, X509 + "X509Pal");
        var getPal = Require(Type(m, X509 + "X509Certificate"), "get_Pal", X509 + "ICertificatePalCore");
        var unsupported = StaticMethod(impl, "Unsupported", "System.Exception", "System.String");
        if (pal.BaseType.FullName != "System.Object" || pal.Fields.Any(f => f.Name == "__windAotCertificate"))
            throw new InvalidDataException("Incompatible .NET 11 CertificatePal layout.");
        var field = new FieldDefinition("__windAotCertificate", FieldAttributes.Assembly | FieldAttributes.InitOnly,
            m.ImportReference(impl));
        pal.Fields.Add(field);

        var ctor = new MethodDefinition(".ctor",
            MethodAttributes.Assembly | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            m.TypeSystem.Void);
        ctor.Parameters.Add(new ParameterDefinition(field.FieldType));
        var objectCtor = new MethodReference(".ctor", m.TypeSystem.Void, m.TypeSystem.Object) { HasThis = true };
        ILProcessor init = Body(ctor);
        init.Emit(OpCodes.Ldarg_0);
        init.Emit(OpCodes.Call, objectCtor);
        init.Emit(OpCodes.Ldarg_0);
        init.Emit(OpCodes.Ldarg_1);
        init.Emit(OpCodes.Stfld, field);
        init.Emit(OpCodes.Ret);

        // Reject the old constructors and handle accessors before publishing
        // the new constructor. No object can mix a SafeHandle with this PAL.
        foreach (var method in pal.Methods.Where(f => !f.IsStatic && f.IsConstructor))
            Refuse(method);
        Refuse(StaticMethod(pal, "FromHandle", iPal, "System.IntPtr"));
        foreach (var method in pal.Methods.Where(f => f.Name is "get_SafeHandle" or "GetCertContext"))
            Refuse(method);
        pal.Methods.Add(ctor);

        Loader(StaticMethod(loader, "LoadCertificatePal", iPal, span), StaticMethod(impl, "Load", app, span));
        Loader(StaticMethod(loader, "LoadCertificatePalFromFile", iPal, "System.String"),
            StaticMethod(impl, "LoadFile", app, "System.String"));
        Loader(StaticMethod(pal, "FromBlob", iPal, span, password, flags), StaticMethod(impl, "FromBlob", app, span, flags));
        Loader(StaticMethod(pal, "FromFile", iPal, "System.String", password, flags),
            StaticMethod(impl, "FromFile", app, "System.String", flags));
        foreach (var source in new[] { span, "System.String" })
            ForwardStatic(Require(x509, "GetCertContentType", X509 + "X509ContentType", source),
                StaticMethod(impl, "GetCertContentType", X509 + "X509ContentType", source));

        // StorePal and the final step of the Windows PKCS#12 loader require
        // Crypt32 stores. Refuse these operations before opening files,
        // handling passwords or attempting to create a key container.
        Refuse(Require(Type(m, X509 + "X509Store"), "Open", "System.Void", X509 + "OpenFlags"));
        const string chars = "System.ReadOnlySpan`1<System.Char>";
        const string limits = X509 + "Pkcs12LoaderLimits";
        foreach (string suffix in new[] { "", "Collection" })
        {
            string name = "LoadPkcs12" + suffix;
            string result = X509 + "X509Certificate2" + suffix;
            Refuse(StaticMethod(loader, name, result, "System.Byte[]", "System.String", flags, limits));
            Refuse(StaticMethod(loader, name, result, span, chars, flags, limits));
            Refuse(StaticMethod(loader, name + "FromFile", result, "System.String", "System.String", flags, limits));
            Refuse(StaticMethod(loader, name + "FromFile", result, "System.String", chars, flags, limits));
        }

        var copy = Body(StaticMethod(pal, "FromOtherCert", iPal, X509 + "X509Certificate"));
        copy.Emit(OpCodes.Ldarg_0);
        copy.Emit(OpCodes.Call, getPal);
        copy.Emit(OpCodes.Castclass, pal);
        copy.Emit(OpCodes.Ldfld, field);
        copy.Emit(OpCodes.Callvirt, m.ImportReference(Require(impl, "Copy", app)));
        copy.Emit(OpCodes.Newobj, ctor);
        copy.Emit(OpCodes.Ret);

        foreach (var method in pal.Methods.Where(f => f.IsVirtual && !f.IsStatic))
        {
            bool wraps = method.ReturnType.FullName == iPal;
            var args = method.Parameters.Where(p => p.ParameterType.FullName != password).ToArray();
            var target = impl.Methods.SingleOrDefault(f => !f.IsStatic && f.IsPublic && f.Name == method.Name &&
                f.ReturnType.FullName == (wraps ? app : method.ReturnType.FullName) &&
                f.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(args.Select(p => p.ParameterType.FullName)));
            if (target == null)
            {
                Refuse(method);
                continue;
            }
            var il = Body(method);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            foreach (var p in args) il.Emit(OpCodes.Ldarg, p);
            il.Emit(OpCodes.Callvirt, m.ImportReference(target));
            if (wraps) il.Emit(OpCodes.Newobj, ctor);
            il.Emit(OpCodes.Ret);
        }

        // Windows normally decodes these through Crypt32. An RSA public key
        // uses its PKCS#1 bytes. EC needs the original curve parameters.
        var rsa = Require(x509, "DecodePublicKey", Crypto + ".AsymmetricAlgorithm",
            Crypto + ".Oid", "System.Byte[]", "System.Byte[]", iPal);
        var decode = Body(rsa);
        for (int i = 0; i < 3; i++) decode.Emit(OpCodes.Ldarg, rsa.Parameters[i]);
        decode.Emit(OpCodes.Call, m.ImportReference(StaticMethod(impl, "DecodePublicKey",
            Crypto + ".AsymmetricAlgorithm", Crypto + ".Oid", "System.Byte[]", "System.Byte[]")));
        decode.Emit(OpCodes.Ret);
        var ec = Body(Require(x509, "DecodeECDsaPublicKey", Crypto + ".ECDsa", iPal));
        ec.Emit(OpCodes.Ldarg_1);
        ec.Emit(OpCodes.Castclass, pal);
        ec.Emit(OpCodes.Ldfld, field);
        ec.Emit(OpCodes.Callvirt, m.ImportReference(Require(impl, "GetECDsaPublicKey", Crypto + ".ECDsa")));
        ec.Emit(OpCodes.Ret);
        const string nameFlags = X509 + "X500DistinguishedNameFlags";
        ForwardStatic(Require(x509, "X500DistinguishedNameDecode", "System.String", "System.Byte[]", nameFlags),
            StaticMethod(impl, "DecodeName", "System.String", "System.Byte[]", nameFlags));

        // Oid(string) first attempts a friendly-name lookup even for dotted
        // numbers. Keep the verified framework's tables without probing the OS.
        var oids = Type(m, Crypto + ".OidLookup");
        const string dictionary = "System.Collections.Generic.Dictionary`2<System.String,System.String>";
        var lookup = StaticMethod(impl, "LookupOid", "System.String", dictionary, "System.String",
            Crypto + ".OidGroup", "System.Boolean");
        foreach (var (name, table) in new[] { ("NativeOidToFriendlyName", "s_oidToFriendlyName"),
                                              ("NativeFriendlyNameToOid", "s_friendlyNameToOid") })
        {
            var source = oids.Fields.Single(f => f.IsStatic && f.Name == table && f.FieldType.FullName == dictionary);
            var method = StaticMethod(oids, name, "System.String", "System.String", Crypto + ".OidGroup", "System.Boolean");
            var il = Body(method);
            il.Emit(OpCodes.Ldsfld, source);
            foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
            il.Emit(OpCodes.Call, m.ImportReference(lookup));
            il.Emit(OpCodes.Ret);
        }

        static ILProcessor Body(MethodDefinition method)
        {
            method.Body = new MethodBody(method);
            return method.Body.GetILProcessor();
        }

        void Loader(MethodDefinition method, MethodDefinition target)
        {
            var il = Body(method);
            il.Emit(OpCodes.Ldarg_0);
            if (method.Parameters.Count == 3) il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call, m.ImportReference(target));
            il.Emit(OpCodes.Newobj, ctor);
            il.Emit(OpCodes.Ret);
        }

        void Refuse(MethodDefinition method)
        {
            var il = Body(method);
            il.Emit(OpCodes.Ldstr, method.Name);
            il.Emit(OpCodes.Call, m.ImportReference(unsupported));
            il.Emit(OpCodes.Throw);
        }
    }
}
