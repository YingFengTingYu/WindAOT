using System.Diagnostics;
static void Check(string key, string expected, bool? expectedSwitch = null)
{
    object? value = AppContext.GetData(key);
    if (value is not string s || s != expected)
        throw new Exception($"{key}: expected string {expected}, got {value}");
    if (expectedSwitch is bool b && (!AppContext.TryGetSwitch(key, out bool actual) || actual != b))
        throw new Exception($"{key}: wrong switch value");
    Console.WriteLine($"{key}={value}");
}
Check("WindAOT.Test.True", "true", true);
Check("WindAOT.Test.False", "false", false);
Check("WindAOT.Test.Number", "47");
Check("WindAOT.Test.String", "wind test");
if (Activity.DefaultIdFormat != ActivityIdFormat.Hierarchical) throw new Exception("Wrong activity format");
Console.WriteLine("Activity=Hierarchical");
AppContext.SetSwitch("WindAOT.Test.True", false);
if (!AppContext.TryGetSwitch("WindAOT.Test.True", out bool v) || v) throw new Exception("SetSwitch did not override");
Console.WriteLine("Override=False");
