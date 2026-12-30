using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Xml.Linq;
using Sig = System.Reflection.Metadata.SignatureTypeCode;

namespace WindAOT;

internal static class AndroidWindowHost
{
    private const string Poll = "windaot_android_poll_event";
    private const string Command = "windaot_android_command";
    private const string Present = "windaot_android_present_rgba";
    internal static readonly string[] DirectPInvokes =
        ["__Internal!" + Poll, "__Internal!" + Command, "__Internal!" + Present];

    // C linkage cannot check a managed declaration against a definition in a
    // different translation unit. Check each alias before trimming, including
    // imports in referenced libraries. Other modules keep normal resolution.
    internal static void ValidateImports(MetadataReader md, string path, bool enabled)
    {
        if (md.GetTableRowCount(TableIndex.ImplMap) == 0) return;
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
            var import = method.GetImport();
            if (import.Module.IsNil ||
                !md.StringComparer.Equals(md.GetModuleReference(import.Module).Name, "__Internal")) continue;
            string name = md.GetString(import.Name);
            if (name is not (Poll or Command or Present)) continue;
            if (!enabled)
                throw new ArgumentException($"'{path}' imports {name}. Select --android-window with --android-project or --check.");
            if (import.Attributes != (MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionCDecl) ||
                (method.Attributes & MethodAttributes.Static) == 0 ||
                (method.ImplAttributes & MethodImplAttributes.PreserveSig) == 0 ||
                method.GetGenericParameters().Count != 0 ||
                md.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters().Count != 0 ||
                !Matches(name, md.GetBlobReader(method.Signature)) ||
                method.GetParameters().Any(p => !md.GetParameter(p).GetMarshallingDescriptor().IsNil))
                throw new ArgumentException($"Invalid --android-window v1 import '{name}' in '{path}' " +
                    $"({md.GetString(method.Name)}). Use the static Cdecl, ExactSpelling, PreserveSig declaration " +
                    "with raw pointers from WindAOT.Android.");
        }
    }

    private static bool Matches(string name, BlobReader signature)
    {
        // Ordinary static IL signature. The calling convention for the
        // unmanaged side is encoded separately on the ImplMap row.
        if (signature.ReadSignatureHeader().RawValue != 0) return false;
        int count = signature.ReadCompressedInteger();
        if (count != (name == Present ? 7 : 5) || signature.ReadSignatureTypeCode() != Sig.Int32) return false;
        for (int i = 0; i < count; ++i)
        {
            Sig element = (name, i) switch
            {
                (Poll, 0) => Sig.Int32,
                (Poll, 2) or (Command, 3) => Sig.Char,
                (Present, 2) => Sig.Byte,
                _ => Sig.Invalid
            };
            if (element != Sig.Invalid && signature.ReadSignatureTypeCode() != Sig.Pointer) return false;
            if (signature.ReadSignatureTypeCode() != (element == Sig.Invalid ? Sig.Int32 : element)) return false;
        }
        return signature.RemainingBytes == 0;
    }

    internal static void ValidatePermission(string value)
    {
        const string prefix = "android.permission.";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length == prefix.Length || value.Length > 255 ||
            value[prefix.Length..].Any(c => c is not (>= 'A' and <= 'Z' or >= '0' and <= '9' or '_')))
            throw new ArgumentException("Use --android-permission android.permission.NAME with uppercase ASCII letters, digits or underscores.");
    }

    internal static void Write(List<string> permissions, string templates, string stage, string cryptoLoad)
    {
        string main = Path.Combine(stage, "app", "src", "main");
        string path = Path.Combine(main, "AndroidManifest.xml");
        var manifest = XElement.Load(path);
        XNamespace android = "http://schemas.android.com/apk/res/android";
        var application = manifest.Element("application")!;
        var activity = application.Elements("activity").Single();
        activity.SetAttributeValue(android + "name", "org.windaot.host.WindowActivity");
        activity.SetAttributeValue(android + "windowSoftInputMode", "adjustResize");
        foreach (string permission in permissions)
            application.AddBeforeSelf(new XElement("uses-permission", new XAttribute(android + "name", permission)));
        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            manifest.Save(writer);

        // The allowlist and manifest always come from the same validated names.
        string java = File.ReadAllText(Path.Combine(templates, "window", "WindowActivity.java"));
        string values = string.Join(", ", permissions.Select(p => "\"" + p + "\""));
        File.WriteAllText(Path.Combine(main, "java", "org", "windaot", "host", "WindowActivity.java"),
            java.Replace("@CRYPTO_LOAD@", cryptoLoad).Replace("@WINDOW_PERMISSIONS@", values));
    }
}
