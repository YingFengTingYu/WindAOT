using System.Runtime.CompilerServices;

const string key = "APP_CONTEXT_BASE_DIRECTORY";
string initial = ReadBase();
if (args.Length > 0 && !string.Equals(initial, args[0], StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("BaseDirectory must refer to the image directory.");
Console.WriteLine(initial.Length > 1 && initial[^1] == Path.DirectorySeparatorChar);
Console.WriteLine(ReferenceEquals(initial, ReadBase()));

string custom = new string(['s','a','m','p','l','e','-','α']);
AppContext.SetData(key, custom);
GC.Collect();
var property = typeof(AppContext).GetProperty(nameof(AppContext.BaseDirectory))!;
Console.WriteLine(ReferenceEquals(custom, property.GetValue(null)));
Console.WriteLine(ReferenceEquals(custom, AppContext.GetData(key)));
Console.WriteLine(ReferenceEquals(custom, ReadBase()));
Console.WriteLine(ReadBase() == custom);
AppContext.SetData(key, string.Empty);
Console.WriteLine(ReadBase() == string.Empty);
AppContext.SetData(key, 23);
string fallback = ReadBase();
Console.WriteLine(fallback == initial);
Console.WriteLine(ReferenceEquals(fallback, ReadBase()));
AppContext.SetData(key, null);
Console.WriteLine(AppContext.GetData(key) == null);
Console.WriteLine(ReferenceEquals(fallback, ReadBase()));
AppContext.SetData(key, "other");
Console.WriteLine(ReadBase() == "other");
AppContext.SetData(key, null);
Console.WriteLine(ReferenceEquals(fallback, ReadBase()));
Console.WriteLine(ReferenceEquals(fallback, property.GetValue(null)));
AppContext.SetData("TRUSTED_PLATFORM_ASSEMBLIES", custom);
Console.WriteLine(ReferenceEquals(custom, AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")));
AppContext.SetData("Sample.Feature", "true");
Console.WriteLine(AppContext.TryGetSwitch("Sample.Feature", out bool enabled) && enabled);
AppContext.SetSwitch("Sample.Feature", false);
Console.WriteLine(AppContext.TryGetSwitch("Sample.Feature", out enabled) && !enabled);

[MethodImpl(MethodImplOptions.NoInlining)]
static string ReadBase() => AppContext.BaseDirectory;
