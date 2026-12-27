using WindAOT;

if (!OperatingSystem.IsWindows()) return;
var root = Directory.CreateTempSubdirectory("wind-staging-");
try
{
    foreach (bool archive in new[] { false, true })
    {
        string source = Path.Combine(root.FullName, archive ? "archive.zip" : "project");
        string destination = source + "-published";
        if (!archive) Directory.CreateDirectory(source);
        string Payload(string path) => archive ? path : Path.Combine(path, "payload");
        File.WriteAllText(Payload(source), "original");
        WithReader(Payload(source), () => Staging.Publish(source, destination, archive));
        if (Path.Exists(source) || File.ReadAllText(Payload(destination)) != "original")
            throw new Exception("Publication was incomplete.");

        if (!archive) Directory.CreateDirectory(source);
        File.WriteAllText(Payload(source), "another");
        try
        {
            Staging.Publish(source, destination, archive);
            throw new Exception("Accepted a conflicting destination.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (File.ReadAllText(Payload(source)) != "another" || File.ReadAllText(Payload(destination)) != "original")
            throw new Exception("A destination conflict changed the source or the destination.");
    }

    var scratch = root.CreateSubdirectory("scratch");
    string held = Path.Combine(scratch.FullName, "held");
    File.WriteAllText(held, "scratch");
    string blocked = held + "-blocked";
    using (File.Open(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    {
        try
        {
            Staging.Publish(held, blocked, archive: true);
            throw new Exception("Moved an exclusively held file.");
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { }
    }
    if (!File.Exists(held) || Path.Exists(blocked)) throw new Exception("A failed move published output.");
    WithReader(held, () => Staging.Clean(scratch.FullName));
    if (Directory.Exists(scratch.FullName)) throw new Exception("Scratch tree still exists.");
}
finally { Staging.Clean(root.FullName); }
Console.WriteLine("PASS temporary Windows locks and conflicting output paths");

static void WithReader(string file, Action action)
{
    using var reader = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    var release = new Thread(() => { Thread.Sleep(80); reader.Dispose(); });
    release.Start();
    try { action(); }
    finally { release.Join(); }
}
