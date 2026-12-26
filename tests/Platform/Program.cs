using System.Reflection;
using System.Drawing;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using System.Diagnostics;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

Console.WriteLine(Uri.TryCreate("ws://127.0.0.1:5088/race", UriKind.Absolute, out var local));
Console.WriteLine(local!.Host);
Console.WriteLine(local.Scheme);
Console.WriteLine(local.AbsoluteUri);
Console.WriteLine(local.ToString());
Console.WriteLine(((object)local).ToString());
Console.WriteLine(new Uri("ws://127.0.0.1:38241/race").ToString());
Console.WriteLine(new Uri("https://Example.org/a%20b/%E6%B1%89%2Fq").ToString());
var uri = new Uri("https://Example.org/path?a=b#sub");
Console.WriteLine(uri.AbsoluteUri);
Console.WriteLine(uri.Fragment);
var builder = new UriBuilder(new Uri("ws://127.0.0.1:9999/track%2F3?old#view"));
Console.WriteLine(builder.Query);
builder.Query = "seat=0";
Console.WriteLine(builder.Uri.AbsoluteUri);
Console.WriteLine(builder.Uri.Port);
Console.WriteLine(builder.Uri.Query);
Console.WriteLine(builder.Uri.AbsolutePath);
Console.WriteLine(builder.Uri.PathAndQuery);
builder.Query = "?seat=1";
builder.Fragment = "other";
Console.WriteLine(builder.Uri.AbsoluteUri);
builder.Query = "";
Console.WriteLine(builder.Uri.AbsoluteUri);
try { Console.WriteLine(new Uri("game/assets", UriKind.Relative).PathAndQuery); }
catch (InvalidOperationException) { Console.WriteLine("relative"); }
Console.WriteLine(Uri.EscapeDataString("A B/#"));
Console.WriteLine(Uri.UnescapeDataString("A%20B%2F%23"));
var gl = Regex.Match("OpenGL ES 3.2", @"OpenGL ES(?:-CM)?\s+(?<major>[0-9]+)\.(?<minor>[0-9]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
Console.WriteLine(gl.Success);
Console.WriteLine(gl.Groups["minor"].Value);
Console.WriteLine(Regex.Replace("layout(binding=1) uniform sampler", @"layout\s*\(\s*binding\s*=\s*\d+\s*\)\s*", string.Empty, RegexOptions.CultureInvariant));
Color color = Color.FromName("YellowGreen");
Console.WriteLine(color.IsKnownColor && !color.IsSystemColor);
Console.WriteLine((int)color.G);
using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
Console.WriteLine(key?.GetValue("ProductName") is string);
Console.WriteLine(Environment.StackTrace.Length > 0);
Console.WriteLine(Format(ulong.MaxValue));
static string Format(UInt128 x) => $"{x + 1}";

Console.WriteLine(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
    (IntPtr.Size == 4 ? System.Runtime.InteropServices.Architecture.X86 : System.Runtime.InteropServices.Architecture.X64));
int seconds = 64, centiseconds = 3;
Console.WriteLine(FormattableString.Invariant($"{seconds / 60}:{seconds % 60:00}.{centiseconds:00}"));
Console.WriteLine((-3).ToString("000"));
var reflector = new Reflector();
Console.WriteLine((int)typeof(Reflector).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)!
    .Invoke(reflector, [31, new Pair(4, 7)])!);
typeof(Reflector).GetMethod("Set")!.Invoke(null, [16]);
Console.WriteLine(Reflector.Current);
try { typeof(Reflector).GetMethod("Set")!.Invoke(null, []); }
catch (TargetParameterCountException) { Console.WriteLine("length"); }
try { typeof(Reflector).GetMethod("Set")!.Invoke(null, ["wrong"]); }
catch (ArgumentException) { Console.WriteLine("type"); }
try { typeof(Reflector).GetMethod("Set")!.Invoke(null, [-1]); }
catch (TargetInvocationException e) { Console.WriteLine(e.InnerException is InvalidOperationException); }
const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
var bound = typeof(Reflector).GetMethod("Add", hidden)!.CreateDelegate<Func<int, Pair, int>>(reflector);
Console.WriteLine(bound(30, new Pair(7, 5)));
var dataField = typeof(Reflector).GetField("data", hidden)!;
dataField.SetValue(reflector, new Pair(12, 30));
Console.WriteLine(((Pair)dataField.GetValue(reflector)!).First);
Console.WriteLine((int)ReadProperty(reflector, "Total")!);
Console.WriteLine((int)reflector.GetType().GetMethod("Add", hidden)!.Invoke(reflector, [3, new Pair(1, 2)])!);
try { dataField.SetValue(reflector, "bad"); }
catch (ArgumentException) { Console.WriteLine("field type"); }
var optional = typeof(Reflector).GetField("optional", hidden)!;
Console.WriteLine(optional.GetValue(reflector) == null);
optional.SetValue(reflector, 80);
Console.WriteLine((int)optional.GetValue(reflector)!);
optional.SetValue(reflector, null);
Console.WriteLine(reflector.Fallback);
var text = typeof(Reflector).GetField("text", hidden)!;
text.SetValue(reflector, "field");
Console.WriteLine((string)ReadProperty(reflector, "Label")!);
try { text.SetValue(reflector, 12); }
catch (ArgumentException) { Console.WriteLine("reference type"); }
static object? ReadProperty(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target);
Array elements = new Pair[] { new(1, 2), new(18, 24) };
Console.WriteLine(((Pair)elements.GetValue(1)!).Second);
foreach (Pair element in elements) Console.WriteLine(element.First);
Array optionalNumbers = new int?[] { null, -6 };
foreach (object? item in optionalNumbers) Console.WriteLine(item == null ? 0 : (int)item);
Array strings = new[] { "array", "test" };
Console.WriteLine((string)strings.GetValue(0)!);
try { elements.GetValue(-1); }
catch (IndexOutOfRangeException) { Console.WriteLine("index"); }
var sample = new Random(37);
var bytes = new byte[11];
sample.NextBytes(bytes);
Console.WriteLine(bytes[10]);
Console.WriteLine(sample.NextInt64(-1234567890123, 1234567890123));
Console.WriteLine(string.Format("item {0}", (object)87));
Console.WriteLine(Path.IsPathFullyQualified(Path.GetTempPath()));
Trace.Listeners.Add(new ConsoleTraceListener());
Trace.WriteLine("trace listener");

readonly record struct Pair(int First, int Second);
sealed class Reflector
{
    public static int Current;
    private Pair data = default;
    private int? optional = null;
    private string text = "initial";
    public int Total => data.First + data.Second;
    public int Fallback => optional ?? -1;
    public string Label => text;
    private int Add(int input, Pair value) => input + value.First + value.Second;
    public static void Set(int value)
    {
        if (value < 0) throw new InvalidOperationException();
        Current = value;
    }
}
