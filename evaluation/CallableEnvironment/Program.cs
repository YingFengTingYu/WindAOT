using System.Reflection;
using System.Runtime.CompilerServices;

// Taking the address before the first call used to replace the managed
// getter with a wrapper that forwarded to itself on Linux.
const string key = "WINDAOT_CALLABLE_ENV_字";
Func<string, string?> read = Environment.GetEnvironmentVariable;
var method = typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), [typeof(string)])!;
var bound = method.CreateDelegate<Func<string, string?>>();
foreach (var expected in new[] { null, "", "α=β", new string('中', 512) + "🌏", null })
{
    Environment.SetEnvironmentVariable(key, expected, EnvironmentVariableTarget.Process);
    unsafe
    {
        delegate* managed<string, string?> address = &Environment.GetEnvironmentVariable;
        if (Read(read, key) != expected || Read(bound, key) != expected || address(key) != expected
            || (string?)method.Invoke(null, [key]) != expected || Environment.GetEnvironmentVariable(key) != expected
            || Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Process) != expected)
            throw new InvalidOperationException("Inconsistent process environment lookup");
    }
}

try { Read(read, null!); throw new InvalidOperationException("Expected a null argument error"); }
catch (ArgumentNullException error) when (error.ParamName == "variable") { }
try { method.Invoke(null, [null]); throw new InvalidOperationException("Expected a wrapped argument error"); }
catch (TargetInvocationException error) when (error.InnerException is ArgumentNullException { ParamName: "variable" }) { }
Console.WriteLine("Environment getter calls and argument checks passed");

[MethodImpl(MethodImplOptions.NoInlining)]
static string? Read(Func<string, string?> getter, string name) => getter(name);
