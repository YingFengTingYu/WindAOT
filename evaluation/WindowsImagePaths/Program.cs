using System.IO.MemoryMappedFiles;

if (args.Length != 3) return 2;
string expectedImage = args[0], expectedBase = args[1], work = args[2];
bool ok = true;

void Check(string name, bool result)
{
    Console.WriteLine($"{name} {result}");
    ok &= result;
}

Check("image", string.Equals(Environment.ProcessPath, expectedImage, StringComparison.OrdinalIgnoreCase));
Check("base", string.Equals(AppContext.BaseDirectory, expectedBase + Path.DirectorySeparatorChar,
    StringComparison.OrdinalIgnoreCase));
Check("environment", Environment.GetEnvironmentVariable("WIND_TEST_PATH") == work);
Check("variable", Environment.GetEnvironmentVariable("WIND_TEST_路径") == work + new string('α', 256));
Check("empty", Environment.GetEnvironmentVariable("WIND_TEST_EMPTY") == "");
Check("absent", Environment.GetEnvironmentVariable("WIND_TEST_ABSENT") is null);
string original = Environment.CurrentDirectory;
try
{
    Directory.SetCurrentDirectory(work);
    Check("current", Environment.CurrentDirectory == work && Directory.GetCurrentDirectory() == work);
    string data = Path.GetFullPath("数据.bin");
    Check("relative", data == Path.Combine(work, "数据.bin") && File.ReadAllBytes(data)[0] == 42);
    try
    {
        using var map = MemoryMappedFile.CreateFromFile(data, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        using var view = map.CreateViewAccessor(0, 4, MemoryMappedFileAccess.Read);
        Check("mapping", view.ReadByte(1) == 37);
    }
    catch (IOException) { Check("mapping", false); }
}
finally
{
    Environment.CurrentDirectory = original;
}
return ok ? 0 : 1;
