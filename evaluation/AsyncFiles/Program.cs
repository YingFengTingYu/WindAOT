static class Program
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static async Task Probe(string path, bool asynchronous, int bufferSize)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Open, Access = FileAccess.ReadWrite, BufferSize = bufferSize,
            Options = asynchronous ? FileOptions.Asynchronous : FileOptions.None
        };
        byte[] bytes = new byte[8197];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 7 + 1);
        using var source = new CancellationTokenSource();
        var token = source.Token;
        var stream = new FileStream(path, options);
        await using (stream)
        {
            // On Unix the reported mode depends on the actual file descriptor.
            // Compare it against CoreCLR on the same platform.
            stream.SetLength(0);
            await stream.WriteAsync(bytes.AsMemory(0, 20), token);
            await stream.WriteAsync(bytes, 20, bytes.Length - 20, token);
            await stream.FlushAsync(token);
            Check(stream.Length == bytes.Length && stream.Position == bytes.Length, "write position");
            stream.Position = 2;
            byte[] read = new byte[35];
            await stream.ReadExactlyAsync(read.AsMemory(1, 33), token);
            Check(read[0] == 0 && read[34] == 0 && read.AsSpan(1, 33).SequenceEqual(bytes.AsSpan(2, 33)), "slice");
            using var destination = new MemoryStream();
            await stream.CopyToAsync(destination, 131, token);
            Check(destination.ToArray().AsSpan().SequenceEqual(bytes.AsSpan(35)), "copy");
            Check(await stream.ReadAsync(read.AsMemory(), token) == 0, "EOF");
            Console.WriteLine($"stream {asynchronous} {stream.IsAsync} {stream.Position} {destination.Length}");
        }
        Check(!stream.CanRead && !stream.CanWrite, "dispose");

        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, options.Options);
        byte[] patch = [0, 64, 65, 66, 0];
        await RandomAccess.WriteAsync(file, patch.AsMemory(1, 3), 3, token);
        source.Cancel();
        try
        {
            await RandomAccess.WriteAsync(file, patch.AsMemory(), 3, token);
            throw new InvalidOperationException("lost cancellation");
        }
        catch (OperationCanceledException ex) { Check(ex.CancellationToken == token, "cancellation token"); }
        byte[] portion = new byte[5];
        int count = await RandomAccess.ReadAsync(file, portion.AsMemory(), 2);
        Check(count == 5 && portion[0] == bytes[2] && portion[4] == bytes[6]
            && portion.AsSpan(1, 3).SequenceEqual(patch.AsSpan(1, 3)), "random access");
        Console.WriteLine($"handle {file.IsAsync} {count} {portion[1]} {portion[3]}");
    }

    static async Task Main()
    {
        string path = Path.Combine(Path.GetTempPath(), "wind-async-" + Guid.NewGuid().ToString("N") + ".dat");
        using (File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write)) { }
        try
        {
            await Probe(path, false, 1);
            await Probe(path, true, 1);
            await Probe(path, true, 4096);
        }
        finally { File.Delete(path); }
        Check(!File.Exists(path), "cleanup");
    }
}
