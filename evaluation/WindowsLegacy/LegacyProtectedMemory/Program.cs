using System.Runtime.InteropServices;
using System.Security;

static void Check(SecureString value, string expected)
{
    if (value.Length != expected.Length) throw new InvalidOperationException("Length");
    nint buffer = Marshal.SecureStringToGlobalAllocUnicode(value);
    try
    {
        if (Marshal.PtrToStringUni(buffer, value.Length) != expected)
            throw new InvalidOperationException("Content");
    }
    finally { Marshal.ZeroFreeGlobalAllocUnicode(buffer); }
}

// Synthetic, public data only. Cross several 16-byte boundaries.
const string sample = "WindAOT \u03a9 0123456789";
using var original = new SecureString();
foreach (char c in sample) original.AppendChar(c);
original.MakeReadOnly();
Check(original, sample);
using var copy = original.Copy();
copy.InsertAt(1, 'X');
copy.RemoveAt(2);
copy.SetAt(0, 'Y');
Check(copy, "YX" + sample.Substring(2));
copy.Clear();
copy.AppendChar('Z');
Check(copy, "Z");
Check(original, sample);
Console.WriteLine("Protected memory round trips and independent copy passed");
