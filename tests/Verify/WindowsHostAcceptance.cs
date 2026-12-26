using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private sealed record WindowsHostRun(string Check, string[] Output);

    // Use the original entry point, but select only the bounded scenarios.
    // The default run changes full-screen state and assumes interactive input.
    private static WindowsHostRun[] TestWindowsHost(string work, string host, string dll, string exe, string[] drivers)
    {
        WindowsHostRun Check(string label, string marker, params string[] options)
        {
            string[] Execute(bool managed)
            {
                string side = managed ? "managed" : "native";
                string temp = Directory.CreateDirectory(Path.Combine(work, "userdata", $"{side} {label} {Guid.NewGuid():N}")).FullName;
                var result = Run(Path.GetDirectoryName(managed ? dll : exe)!, managed ? host : exe,
                    managed ? [dll, .. options] : options, new() { ["TEMP"] = temp, ["TMP"] = temp },
                    expected: null, timeout: 90_000);
                File.WriteAllText(Path.Combine(work, "logs", $"{side}-{label}.txt"), result.Output + result.Error);
                if (result.Exit != 0 || result.Error != "" || !result.Output.StartsWith("PASS ", StringComparison.Ordinal) ||
                    !result.Output.Contains(marker, StringComparison.Ordinal))
                    throw new InvalidDataException($"{side} {label} exited {result.Exit}.\n{result.Output}{result.Error}");
                return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }

            string[] reference = Execute(true), actual = Execute(false);
            if (!reference.SequenceEqual(actual))
                throw new InvalidDataException($"{label}: different output from .NET and native WindowsWindowSmoke.");
            Console.WriteLine($"PASS {label}: {actual[^1]}");
            return new(label, actual);
        }

        var runs = new List<WindowsHostRun>
        {
            Check("refresh", "Windows refresh modes and fallbacks", "--refresh"),
            Check("selection", "Auto=", "--selection")
        };
        foreach (string backend in drivers)
            runs.Add(Check("runtime-" + backend, " triangles.", "--runtime", backend));
        return runs.ToArray();
    }
}
