using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

static void Expect(string? value, string? expected, string key)
{
    if (value != expected)
        throw new InvalidDataException($"{key}: expected {expected ?? "(absent)"}, got {value ?? "(absent)"}");
}

string root = Path.Combine(Path.GetTempPath(), "wind-config-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    const string name = "配置 settings.json";
    string file = Path.Combine(root, name);
    File.WriteAllText(file, """
        {"App":{"Revision":0,"标题":"最初 📚","Flags":["one","two"],"Color":"red","Old":true}}
        """);
    using var files = new PhysicalFileProvider(root)
    {
        UsePollingFileWatcher = false,
        UseActivePolling = false
    };
    var configuration = new ConfigurationBuilder()
        .AddJsonFile(files, name, optional: false, reloadOnChange: true)
        .AddInMemoryCollection(new Dictionary<string, string?> { ["app:color"] = "blue" })
        .Build();
    using var lifetime = (IDisposable)configuration;
    var section = configuration.GetSection("APP");

    void Check(string revision, string title, string flag, string? second, string? old)
    {
        Expect(section["revision"], revision, "App:Revision");
        Expect(configuration["app:标题"], title, "App:标题");
        Expect(section["Flags:0"], flag, "App:Flags:0");
        Expect(section["Flags:1"], second, "App:Flags:1");
        Expect(section["Color"], "blue", "App:Color");
        Expect(section["Old"], old, "App:Old");
    }

    void Replace(string json, string revision)
    {
        using var changed = new ManualResetEventSlim();
        using var registration = ChangeToken.OnChange(configuration.GetReloadToken, () =>
        {
            if (section["Revision"] == revision)
                changed.Set();
        });
        string staged = Path.Combine(root, "next.tmp");
        File.WriteAllText(staged, json);
        File.Move(staged, file, overwrite: true);
        if (!changed.Wait(TimeSpan.FromSeconds(8)))
            throw new TimeoutException("No matching JSON reload for " + revision);
    }

    Check("0", "最初 📚", "one", "two", "True");
    Console.WriteLine("initial nested unicode overlay");
    Replace("""
        {"app":{"revision":1,"标题":"更新 🚀","flags":["three"],"color":"orange"}}
        """, "1");
    Check("1", "更新 🚀", "three", null, null);
    Console.WriteLine("reloaded removed keys");
    Replace("""
        {"App":{"Revision":2,"标题":"完成 ✓","Flags":["four","five"],"Color":"green","Old":false}}
        """, "2");
    Check("2", "完成 ✓", "four", "five", "False");
    Console.WriteLine("reloaded restored keys overlay");
}
finally
{
    Directory.Delete(root, recursive: true);
}
