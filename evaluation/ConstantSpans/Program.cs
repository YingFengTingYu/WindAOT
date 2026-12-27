using System.Runtime.InteropServices;

// Keep each span on the evaluation stack. A typed local or a user-defined
// helper with a span parameter would supply the missing layout independently.
Console.WriteLine(new string(['A', '\u03b1', 'C', '4', '5', '6', '7', '8']) == "A\u03b1C45678");
Console.WriteLine(MemoryMarshal.GetReference((ReadOnlySpan<ushort>)[0x1234, 0x5678, 0x90ab, 0xcdef]) == 0x1234);
Console.WriteLine(MemoryMarshal.GetReference((ReadOnlySpan<uint>)[0x12345678, 1, 2, 3]) == 0x12345678);
Console.WriteLine(MemoryMarshal.GetReference((ReadOnlySpan<ulong>)[0x0123456789abcdef, 2, 3]) == 0x0123456789abcdef);
