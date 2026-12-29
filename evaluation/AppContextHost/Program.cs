using System.Runtime.InteropServices;

static void Require(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
}

const string RidKey = "RUNTIME_IDENTIFIER";
const string BaseKey = "APP_CONTEXT_BASE_DIRECTORY";
object? originalRid = AppContext.GetData(RidKey);
string mode = args.Length == 0 ? "" : args[0];
if (args.Length > 1) Require(originalRid as string == args[1], "startup RID");
if (mode == "override") AppContext.SetData(RidKey, "custom-rid");
if (mode == "nonstring") AppContext.SetData(RidKey, 17);
string rid = RuntimeInformation.RuntimeIdentifier;
Require(rid == (AppContext.GetData(RidKey) as string ?? "unknown"), "RID first read");
AppContext.SetData(RidKey, "later-rid");
Require((string?)AppContext.GetData(RidKey) == "later-rid" && RuntimeInformation.RuntimeIdentifier == rid, "cached RID");
AppContext.SetData(RidKey, originalRid);

string directory = AppContext.BaseDirectory;
object? configured = AppContext.GetData(BaseKey);
if (configured is string value)
    Require(directory == value, "configured base");
else
{
    string expected = Path.GetDirectoryName(Environment.ProcessPath) ?? "";
    if (expected.Length != 0 && !Path.EndsInDirectorySeparator(expected)) expected += Path.DirectorySeparatorChar;
    Require(directory == expected, "process directory");
}
AppContext.SetData(BaseKey, "新 目录");
Require(AppContext.BaseDirectory == "新 目录", "explicit base");
AppContext.SetData(BaseKey, 42);
Require(AppContext.BaseDirectory == directory, "non-string base");
AppContext.SetData(BaseKey, null);
Require(AppContext.BaseDirectory == directory, "default base");
AppContext.SetData(BaseKey, configured);

string[] keys = { "TRUSTED_PLATFORM_ASSEMBLIES", "NATIVE_DLL_SEARCH_DIRECTORIES", "PLATFORM_RESOURCE_ROOTS", "APP_PATHS" };
foreach (string key in keys)
{
    object? initial = AppContext.GetData(key);
    if (mode == "native") Require(initial is null, key);
    if (mode == "coreclr" && key == keys[0]) Require(initial is string { Length: > 0 }, key);
    var marker = new object();
    AppContext.SetData(key, marker);
    Require(ReferenceEquals(marker, AppContext.GetData(key)), "explicit " + key);
    AppContext.SetData(key, null);
    Require(AppContext.GetData(key) is null, "explicit null " + key);
    AppContext.SetData(key, initial);
}

Require(AppContext.GetData("runtime_identifier") is null, "case-sensitive");
Require(AppContext.GetData("AppContextHost.Missing") is null, "missing");
try
{
    AppContext.GetData(null!);
    throw new InvalidOperationException("missing validation");
}
catch (ArgumentNullException ex)
{
    Require(ex.ParamName == "name", "null argument");
}
Console.WriteLine("AppContextHost PASS");
