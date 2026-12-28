using static System.Environment;

const string key = "WINDAOT_PROCESS_ENV_测试_🌏";
const string other = "WINDAOT_PROCESS_ENV_EMPTY";
const EnvironmentVariableTarget process = EnvironmentVariableTarget.Process;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

// Confine writes to this process and inspect only the two test keys.
SetEnvironmentVariable(key, null);
SetEnvironmentVariable(other, null);
Require(GetEnvironmentVariable(key) == null && !GetEnvironmentVariables().Contains(key), "unset");
SetEnvironmentVariable(other, "", process);
Require(GetEnvironmentVariable(other, process) == "", "empty value");
SetEnvironmentVariable(key, "a=字=🌏");
var first = GetEnvironmentVariables(process);
Require((string?)first[key] == "a=字=🌏" && (string?)first[other] == "", "snapshot");
Console.WriteLine("absent, empty and Unicode values passed");

foreach (int length in new[] { 1, 123, 124, 125, 126, 127, 128, 129, 512, 8192 })
{
    string value = new string('中', length) + "🌏=";
    SetEnvironmentVariable(key, value);
    Require(GetEnvironmentVariable(key) == value && (string?)GetEnvironmentVariables()[key] == value, "resize");
    Require(ExpandEnvironmentVariables("[%" + key + "%]") == "[" + value + "]", "expansion");
}
SetEnvironmentVariable(other, null, process);
SetEnvironmentVariable(key, null);
Require(GetEnvironmentVariable(other) == null && !GetEnvironmentVariables().Contains(key), "removed");
Require((string?)first[key] == "a=字=🌏" && (string?)first[other] == "", "snapshot changed");
Console.WriteLine("resize, expansion and removal passed");

try { SetEnvironmentVariable("WINDAOT_INVALID=KEY", "value"); throw new Exception("invalid key accepted"); }
catch (ArgumentException error) when (error.ParamName == "variable") { }
try { SetEnvironmentVariable("", "value"); throw new Exception("empty key accepted"); }
catch (ArgumentException error) when (error.ParamName == "variable") { }
try { GetEnvironmentVariable(null!); throw new Exception("null key accepted"); }
catch (ArgumentNullException error) when (error.ParamName == "variable") { }
Console.WriteLine("key validation passed");
