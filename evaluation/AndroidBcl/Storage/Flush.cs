using System.IO.MemoryMappedFiles;

internal static partial class Program
{
    private const string Case = "Flush";

    private static void Run(string path, long offset)
    {
        path += ".wa-flush";
        bool created = false;
        try
        {
            using var map = MemoryMappedFile.CreateFromFile(path, FileMode.CreateNew, null, 1741);
            created = true;
            using var view = map.CreateViewAccessor();
            view.Write(0, (byte)0x5a);
            if (OperatingSystem.IsAndroid())
            {
                // The Android test link wraps msync only for this marked view.
                try
                {
                    view.Flush();
                    throw new InvalidOperationException("expected injected msync EIO");
                }
                catch (IOException) { }
            }
            view.Write(0, (byte)0);
            view.Flush();
        }
        finally
        {
            if (created) File.Delete(path);
        }
    }
}
