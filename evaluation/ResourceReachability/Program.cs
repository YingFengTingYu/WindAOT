using System.Resources;
using System.Runtime.CompilerServices;

// Each mode produces a separate IL closure. A direct Assembly API in the
// ResourceManager test would mask an incorrectly pruned constructor source.
// Build in Release with -p:ResourceProbe=STRINGS, MANIFEST, DYNAMIC or SRONLY.
#if !DYNAMIC && !SRONLY
var assembly = typeof(Enumerable).Assembly;
const string root = "FxResources.System.Linq.SR";
#endif
#if SRONLY
// No direct constructor or manifest API. This must keep the framework
// string set used by the reachable throw path in System.Linq.
try
{
    _ = Enumerable.Empty<int>().First();
    throw new Exception("Expected InvalidOperationException");
}
catch (InvalidOperationException e)
{
    if (e.Message != "Sequence contains no elements")
        throw new Exception("Incorrect framework error text: " + e.Message);
}
#elif MANIFEST
var name = root + ".resources";
var names = assembly.GetManifestResourceNames();
if (Array.IndexOf(names, name) < 0 || assembly.GetManifestResourceInfo(name) is null)
    throw new Exception("Missing manifest entry");
using var stream = assembly.GetManifestResourceStream(name);
if (stream == null || stream.ReadByte() != 0xCE)
    throw new Exception("Missing manifest data");
// A direct Assembly reader can observe a non-set payload even in a
// framework module that contributes an ordinary ResourceManager set.
const string descriptor = "ILLink.Descriptors.xml";
using var xml = assembly.GetManifestResourceStream(descriptor);
if (Array.IndexOf(names, descriptor) < 0 || xml == null || xml.ReadByte() < 0)
    throw new Exception("Missing framework descriptor");
#elif DYNAMIC
// The resource type is selected at runtime. A missing set must throw.
Type type = args.Length == 0 ? typeof(Enumerable) : typeof(Console);
try
{
    Read(type);
    throw new Exception("Expected MissingManifestResourceException");
}
catch (MissingManifestResourceException) { }

// Also require data from an assembly selected by the caller. A missing
// collection alone would still throw if every resource had been dropped.
if (ReadSet(args.Length == 0 ? typeof(Enumerable) : typeof(ILookup<,>)) != "Sequence contains no elements")
    throw new Exception("Missing dynamic resource set");

[MethodImpl(MethodImplOptions.NoInlining)]
static string ReadSet(Type type) =>
    new ResourceManager("FxResources.System.Linq.SR", type.Assembly).GetString("NoElements");

[MethodImpl(MethodImplOptions.NoInlining)]
static string Read(Type type) => new ResourceManager(type).GetString("NoElements");
#else
var manager = new ResourceManager(root, assembly);
if (manager.GetString("NoElements") != "Sequence contains no elements" ||
    manager.GetObject("DoesNotExist") != null)
    throw new Exception("Wrong resource set");
#endif
Console.WriteLine("Resource lookup passed");
