internal static partial class Program
{
    private const string Case = "Temp";

    private static void Run(string unused, long offset)
    {
        string directory = Path.GetTempPath();
        Require(Path.IsPathFullyQualified(directory) && Path.EndsInDirectorySeparator(directory), "temp path");
        string path = Path.GetTempFileName();
        try
        {
            Require(Path.GetDirectoryName(path) == Path.TrimEndingDirectorySeparator(directory), "temp parent");
            Require(new FileInfo(path).Length == 0, "empty temp file");
            File.WriteAllText(path, "临时\U0001F331");
            Require(File.ReadAllText(path) == "临时\U0001F331", "temp contents");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
