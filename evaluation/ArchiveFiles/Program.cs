using System.IO.Compression;
using System.Text;

static ZipArchiveEntry Entry(ZipArchive zip, string name) =>
    zip.GetEntry(name) ?? throw new InvalidDataException("Missing " + name);

static void Check(Stream source, byte[] expected, string name)
{
    using (source)
    using (var bytes = new MemoryStream())
    {
        source.CopyTo(bytes, 4096);
        if (!bytes.ToArray().AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("Content mismatch in " + name);
    }
}

const string folder = "中文 目录";
const string note = folder + "/说明.txt";
const string added = folder + "/新增.txt";
const string reference = folder + "/reference.br";
const string encoded = folder + "/encoded.br";
var text = Encoding.UTF8.GetBytes("修订后 ✨");
var phrase = Encoding.UTF8.GetBytes("目录/档案 01 — café, 风筝 🪁\n");
var plain = new byte[1024 * phrase.Length];
for (int i = 0; i < plain.Length; i += phrase.Length) phrase.CopyTo(plain, i);
// Produced once by .NET 11 BrotliEncoder (quality 6, window 22) from plain.
// The decoder must handle this independent input as well as this run's encoder.
byte[] frame = Convert.FromBase64String(
    "G/+fAMTy1r+kW/8NMZpN6ULRJDNBYiM0Scr206QmtFyYlgdW8ro7qRuDNiEtyUsAOOtPZ7wWZRb8OgJZ");
var data = new byte[131089];
for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 17 + i / 251);

string root = Path.Combine(Path.GetTempPath(), "wind-archive-" + Guid.NewGuid().ToString("N"));
string source = Path.Combine(root, "source");
string file = Path.Combine(root, "存档.zip");
string dest = Path.Combine(root, "output");
Directory.CreateDirectory(root);
try
{
    Directory.CreateDirectory(Path.Combine(source, folder, "空"));
    File.WriteAllBytes(Path.Combine(source, note), plain);
    File.WriteAllBytes(Path.Combine(source, reference), frame);
    File.WriteAllBytes(Path.Combine(source, "keep.bin"), data);
    File.WriteAllBytes(Path.Combine(source, "delete.txt"), text);
    ZipFile.CreateFromDirectory(source, file, CompressionLevel.Fastest, includeBaseDirectory: false);
    using (var archive = ZipFile.Open(file, ZipArchiveMode.Update))
    {
        using (var edit = Entry(archive, note).Open())
        {
            if (edit.Length != plain.Length || edit.ReadByte() != plain[0])
                throw new InvalidDataException("Original note");
            edit.Position = 0;
            edit.Write(text);
            edit.SetLength(edit.Position);
        }
        Entry(archive, "delete.txt").Delete();
        using (var output = archive.CreateEntry(added, CompressionLevel.NoCompression).Open())
            output.Write(text);
        using var sink = archive.CreateEntry(encoded, CompressionLevel.NoCompression).Open();
        using var brotli = new BrotliStream(sink, CompressionLevel.Fastest, leaveOpen: true);
        brotli.Write(plain, 0, 113);
        brotli.Write(plain.AsSpan(113));
    }
    Console.WriteLine("created updated");

    using (var archive = ZipFile.OpenRead(file))
    {
        if (archive.GetEntry("delete.txt") != null || Entry(archive, note).Name != "说明.txt")
            throw new InvalidDataException("Entry list");
        Check(Entry(archive, note).Open(), text, note);
        Check(Entry(archive, added).Open(), text, added);
        Check(Entry(archive, "keep.bin").Open(), data, "keep.bin");
        Console.WriteLine("read modified added preserved");
        foreach (var name in new[] { reference, encoded })
            Check(new BrotliStream(Entry(archive, name).Open(), CompressionMode.Decompress), plain, name);
        Console.WriteLine("brotli reference and stream");
    }

    Directory.CreateDirectory(Path.Combine(dest, folder));
    File.WriteAllBytes(Path.Combine(dest, note), plain);
    ZipFile.ExtractToDirectory(file, dest, overwriteFiles: true);
    Check(File.OpenRead(Path.Combine(dest, note)), text, note);
    Check(File.OpenRead(Path.Combine(dest, added)), text, added);
    Check(File.OpenRead(Path.Combine(dest, reference)), frame, reference);
    Check(File.OpenRead(Path.Combine(dest, "keep.bin")), data, "keep.bin");
    if (File.Exists(Path.Combine(dest, "delete.txt")) || !Directory.Exists(Path.Combine(dest, folder, "空")))
        throw new InvalidDataException("Extracted tree");
    Console.WriteLine("extracted overwritten empty directory");

    // Optional output lets an independent reader inspect this host's archive.
    if (args.Length == 1) File.Copy(file, args[0]);
}
finally
{
    Directory.Delete(root, recursive: true);
}
