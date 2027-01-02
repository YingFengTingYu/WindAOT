using System.Text;

internal static partial class Program
{
    private static void FileContents()
    {
        string folder = Directory.CreateTempSubdirectory("wind-file-").FullName;
        string path = Path.Combine(folder, "字形-🍎.txt");
        try
        {
            const string text = "e\u0301\0 文\r\n🍎";
            Func<string, string> read = File.ReadAllText;
            foreach (Encoding encoding in new Encoding[]
                { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) })
            {
                File.WriteAllText(path, text, encoding);
                Check(File.ReadAllText(path) == text && read(path) == text, "BOM " + encoding.WebName);
            }

            File.WriteAllText(path, text);
            Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text)), "UTF-8 without BOM");
            File.WriteAllBytes(path, new byte[] { 0x61, 0xe2, 0x82, 0x62 });
            Check(File.ReadAllText(path) == "a\ufffdb", "truncated UTF-8 sequence");
            File.WriteAllText(path, (string?)null);
            Check(File.Exists(path) && File.ReadAllBytes(path).Length == 0, "empty file");
            File.Delete(path);
            File.Delete(path);
            Check(!File.Exists(path) && !File.Exists(folder) && !File.Exists(null), "missing file");

            try { _ = File.ReadAllBytes(path); throw new Exception("missing file accepted"); }
            catch (FileNotFoundException e) { Check(e.FileName == path, "missing filename"); }
            try { File.WriteAllText(Path.Combine(path, "missing"), text); throw new Exception("missing parent accepted"); }
            catch (DirectoryNotFoundException) { }
            try { _ = File.ReadAllText(folder); throw new Exception("directory read as text"); }
            catch (UnauthorizedAccessException) { }
            try { File.Delete(folder); throw new Exception("directory deleted as file"); }
            catch (UnauthorizedAccessException) { }
            Check(Directory.Exists(folder), "directory survived");
        }
        finally { Directory.Delete(folder, recursive: true); }
        Console.WriteLine("PASS files BOM bytes exceptions");
    }
}
