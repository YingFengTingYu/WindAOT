using System.Text;

static class ReaderChecks
{
    internal static void Run()
    {
        using TextReader input = new StringReader("A\r\nB\nC\rD");
        Console.WriteLine(input.Peek());
        Console.WriteLine(input.ReadLine());
        Console.WriteLine(input.Read());
        Console.WriteLine(input.ReadLine());
        Console.WriteLine(input.ReadToEnd() == "C\rD");
        Console.WriteLine(input.ReadToEnd() == "");
        Console.WriteLine(input.ReadLine() == null);
        input.Dispose();
        try { input.ReadToEnd(); }
        catch (ObjectDisposedException) { Console.WriteLine("reader closed"); }
        try { _ = new StringReader(null!); }
        catch (ArgumentNullException) { Console.WriteLine("null text"); }
        using var memory = new MemoryStream(Encoding.UTF8.GetBytes("first\r\nsecond\rthird"));
        using var reader = new StreamReader(memory, Encoding.UTF8, true, 128, true);
        Console.WriteLine(memory.Position == 0);
        Console.WriteLine(reader.ReadLine());
        Console.WriteLine(reader.ReadToEnd() == "second\rthird");
        Console.WriteLine(reader.EndOfStream);
        reader.Dispose();
        Console.WriteLine(memory.CanRead);
        using var closed = new MemoryStream();
        new StreamReader(closed, Encoding.UTF8, true, 128, false).Dispose();
        Console.WriteLine(!closed.CanRead);
        try { _ = new StreamReader(memory, Encoding.UTF8, true, 0, true); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("bad buffer"); }
        try { _ = new StreamReader(closed); }
        catch (ArgumentException) { Console.WriteLine("closed source"); }

        var utf8 = new UTF8Encoding(false, true);
        string first = new string('a', 127) + "😀";
        using var split = new MemoryStream(utf8.GetBytes(first + "\r\n最后"));
        using TextReader buffered = new StreamReader(split, utf8, true, 128, true);
        Console.WriteLine(buffered.ReadLine() == first);
        Console.WriteLine(buffered.ReadToEnd() == "最后");
        using var truncated = new MemoryStream([0xf0, 0x9f]);
        using var strict = new StreamReader(truncated, utf8, false, 128, true);
        try { _ = strict.ReadToEnd(); }
        catch (DecoderFallbackException) { Console.WriteLine("truncated"); }
        byte[] invalid = [0xed, 0xb1, 0xbc, 0x41, 0xf4, 0x90, 0x80, 0x80, 0xe2, 0x82, 0x42];
        Console.WriteLine(Convert.ToHexString(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(invalid))));
        using var malformed = new MemoryStream(invalid);
        using var fallback = new StreamReader(malformed);
        Console.WriteLine(fallback.ReadToEnd() == Encoding.UTF8.GetString(invalid));
        using var marked = new MemoryStream([0xef, 0xbb, 0xbf, 0x41]);
        using var literal = new StreamReader(marked, utf8, false, 128, true);
        Console.WriteLine(literal.ReadToEnd() == "\ufeffA");
        marked.Position = 0;
        using var detected = new StreamReader(marked, Encoding.ASCII, true, 128, true);
        Console.WriteLine(detected.ReadToEnd() == "A" && detected.CurrentEncoding.CodePage == 65001);

        string path = Path.GetTempFileName();
        try
        {
            CheckEncoding(path, Encoding.UTF8);
            CheckEncoding(path, utf8);
            CheckEncoding(path, new UTF8Encoding(true));
            CheckEncoding(path, Encoding.Unicode);
            CheckEncoding(path, Encoding.BigEndianUnicode);
            CheckEncoding(path, Encoding.UTF32);
            CheckEncoding(path, new UTF32Encoding(true, true));
            File.WriteAllText(path, "你好", new UnicodeEncoding(true, false));
            Console.WriteLine(File.ReadAllText(path, Encoding.BigEndianUnicode));
            using (var fromPath = new StreamReader(path, Encoding.BigEndianUnicode))
                Console.WriteLine(fromPath.ReadToEnd());
            File.WriteAllText(path, "abc".AsSpan(1), Encoding.ASCII);
            Console.WriteLine(File.ReadAllText(path, Encoding.ASCII));
            try { File.WriteAllText(path, "wrong", null!); }
            catch (ArgumentNullException) { Console.WriteLine(File.ReadAllText(path)); }
            try { _ = File.ReadAllText(path, null!); }
            catch (ArgumentNullException) { Console.WriteLine("null encoding"); }
            try { File.WriteAllText(path, "\ud800", utf8); }
            catch (EncoderFallbackException) { Console.WriteLine("strict encode"); }
        }
        finally { File.Delete(path); }
    }

    private static void CheckEncoding(string path, Encoding encoding)
    {
        const string text = "风😀\0A";
        File.WriteAllText(path, text, encoding);
        Console.WriteLine(Convert.ToHexString(File.ReadAllBytes(path)));
        Console.WriteLine(File.ReadAllText(path) == text);
        File.WriteAllText(path, (string?)null, encoding);
        Console.WriteLine(Convert.ToHexString(File.ReadAllBytes(path)) == Convert.ToHexString(encoding.GetPreamble()));

        // Supply one byte at a time, including a split surrogate pair.
        byte[] bytes = encoding.GetBytes(text);
        var decoder = encoding.GetDecoder();
        char[] chars = new char[encoding.GetMaxCharCount(bytes.Length)];
        int length = 0;
        for (int i = 0; i < bytes.Length; ++i)
            length += decoder.GetChars(bytes, i, 1, chars, length, i == bytes.Length - 1);
        Console.WriteLine(new string(chars, 0, length) == text);
        decoder.Reset();
        Console.WriteLine(decoder.GetChars(bytes, chars, true) == text.Length);
    }
}
