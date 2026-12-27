using System.IO;

internal static class Program
{
    static void Main()
    {
        int cases = 0;
        foreach (int gap in new[] { 0, 1, 64, 65, 1023, 1024, 1025, 2048, 4099 })
        foreach (int alignment in new[] { 0, 1, 7, 15 })
        for (int operation = 0; operation < 3; ++operation)
        {
            Check(gap, alignment, operation);
            cases++;
        }
        Console.WriteLine(cases);
    }

    static unsafe void Check(int gap, int alignment, int operation)
    {
        const int initial = 3;
        const byte sentinel = 0xA5;
        int count = operation == 0 ? 0 : operation == 1 ? 1 : 3;
        int end = initial + gap + count;
        byte[] bytes = new byte[end + 64];
        for (int i = 0; i < bytes.Length; ++i) bytes[i] = sentinel;

        fixed (byte* start = bytes)
        {
            // Align the gap itself, independently of the managed array address.
            int offset = 16 + ((alignment - (int)((nuint)(start + initial) & 15)) & 15);
            using var stream = new UnmanagedMemoryStream(start + offset, initial, end + 1, FileAccess.ReadWrite);
            if (operation == 0)
            {
                stream.Position = 1;
                stream.SetLength(end);
            }
            else
            {
                stream.Position = initial + gap;
                if (operation == 1) stream.WriteByte(10);
                else stream.Write(new byte[] { 10, 11, 12 }, 0, 3);
            }
            if (stream.Length != end || stream.Position != (operation == 0 ? 1 : end))
                throw new InvalidOperationException("Incorrect stream extent.");

            for (int i = 0; i < bytes.Length; ++i)
            {
                int index = i - offset;
                int expected = index < initial || index >= end ? sentinel
                    : index < initial + gap ? 0 : 10 + index - initial - gap;
                if (bytes[i] != expected) throw new InvalidOperationException("Gap, payload or guard changed.");
            }
        }
    }
}
