using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Dn2Cpp;

const MethodImportAttributes cdecl = MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionCDecl;
const MethodImportAttributes winapi = MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionWinApi;

static void Require(bool success)
{
    if (!success) throw new InvalidOperationException("QCall recognition changed.");
}

// The compiler normalizes CallConvCdecl from UnmanagedCallConvAttribute before matching.
foreach (string path in args.Length == 0 ? [typeof(object).Assembly.Location] : args)
{
    using var file = File.OpenRead(path);
    using var pe = new PEReader(file);
    var reader = pe.GetMetadataReader();
    int major = reader.GetAssemblyDefinition().Version.Major;
    int memset = 0, update = 0;
    foreach (var h in reader.MethodDefinitions)
    {
        var method = reader.GetMethodDefinition(h);
        if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
        if (CoreIntrinsics.IsCoreClrSpanMemset(reader, h, cdecl)) memset++;
        if (CoreIntrinsics.IsCoreClrMetadataUpdateQuery(reader, h, winapi)) update++;
    }
    if (major is 8 or 10 or 11) Require(memset == (major == 11 ? 1 : 0) && update == 1);
    Console.WriteLine($"CoreLib {major} memset={memset} metadata={update}");
}

// Metadata only. No synthetic image is loaded or linked.
static bool Match(bool memory, byte[] signature, bool wrongAccess = false, bool foreign = false,
    bool wrongOwner = false, bool wrongEntry = false, bool wrongModule = false, bool wrongAbi = false)
{
    var metadata = new MetadataBuilder();
    StringHandle Name(string text) => metadata.GetOrAddString(text);
    metadata.AddModule(0, Name("Test"), default, default, default);
    metadata.AddAssembly(Name(foreign ? "Other" : "System.Private.CoreLib"), new Version(11, 0), default, default, 0, 0);
    var start = MetadataTokens.MethodDefinitionHandle(1);
    metadata.AddTypeDefinition(0, default, Name("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), start);
    metadata.AddTypeDefinition(TypeAttributes.Abstract | TypeAttributes.Sealed,
        Name(memory ? "System" : "System.Reflection.Metadata"),
        Name(wrongOwner ? "Other" : memory ? "SpanHelpers" : "MetadataUpdater"), default,
        MetadataTokens.FieldDefinitionHandle(1), start);
    var access = wrongAccess ? MethodAttributes.Public : memory ? MethodAttributes.Private : MethodAttributes.Assembly;
    var method = metadata.AddMethodDefinition(
        access | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PinvokeImpl,
        MethodImplAttributes.PreserveSig, Name(memory ? "memset" : "<IsApplyUpdateSupported>g____PInvoke|1_0"),
        metadata.GetOrAddBlob(signature), -1, MetadataTokens.ParameterHandle(1));
    metadata.AddMethodImport(method, winapi, Name(wrongEntry ? "Other" : memory ? "memset" : "AssemblyNative_IsApplyUpdateSupported"),
        metadata.AddModuleReference(Name(wrongModule ? "Other" : "QCall")));
    var image = new BlobBuilder();
    new MetadataRootBuilder(metadata).Serialize(image, 0, 0);
    using var provider = MetadataReaderProvider.FromMetadataImage(image.ToImmutableArray());
    var reader = provider.GetMetadataReader();
    return memory ? CoreIntrinsics.IsCoreClrSpanMemset(reader, method, wrongAbi ? winapi : cdecl)
        : CoreIntrinsics.IsCoreClrMetadataUpdateQuery(reader, method, wrongAbi ? cdecl : winapi);
}

foreach (bool memory in new[] { true, false })
{
    byte[] signature = memory ? [0, 3, 15, 1, 15, 1, 8, 25] : [0, 0, 8];
    Require(Match(memory, signature));
    Require(!Match(memory, signature, wrongAccess: true));
    Require(!Match(memory, signature, foreign: true));
    Require(!Match(memory, signature, wrongOwner: true));
    Require(!Match(memory, signature, wrongEntry: true));
    Require(!Match(memory, signature, wrongModule: true));
    Require(!Match(memory, signature, wrongAbi: true));
    // Changing any signature byte, including signedness and the return type, must fail closed.
    for (int i = 0; i < signature.Length; i++)
    {
        signature[i] ^= 1;
        Require(!Match(memory, signature));
        signature[i] ^= 1;
    }
}
Console.WriteLine("Import controls passed");
