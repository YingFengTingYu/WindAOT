using System.Runtime.InteropServices;

static class Program
{
    [DllImport("BufferInterop", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int ChangeWide(ref string slot);
    [DllImport("BufferInterop", CharSet = CharSet.Ansi)]
    static extern int ChangeNarrow(ref string slot);
    [DllImport("BufferInterop", CharSet = CharSet.Ansi, EntryPoint = "ChangeNarrow")]
    static extern int ReadNarrow([In] ref string slot);
    [DllImport("BufferInterop")]
    static extern int ChangeUtf8([In, Out, MarshalAs(UnmanagedType.LPUTF8Str)] ref string slot);
    [DllImport("BufferInterop", CharSet = CharSet.Unicode)]
    static extern int Empty(ref string? slot);
    [DllImport("BufferInterop")]
    static extern void Populate([MarshalAs(UnmanagedType.LPWStr)] out string left,
        [MarshalAs(UnmanagedType.LPStr)] out string right);

    sealed class Box
    {
        public string Text = "A水";
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static void Strings()
    {
        var box = new Box();
        var original = box.Text;
        int result = ChangeWide(ref box.Text);
        int error = Marshal.GetLastWin32Error();
        Check(result == 17 && box.Text == "B中!" && original == "A水", "UTF-16 reallocation");
        Check(error == 715, "last error");
        var value = "begin";
        Check(ReadNarrow(ref value) == 19 && value == "begin", "input only");
        Check(ChangeNarrow(ref value) == 19 && value == "Begin", "ANSI in place");
        value = "中";
        Check(ChangeUtf8(ref value) == 21 && value == "🌰", "UTF-8 replacement");
        string? empty = null;
        Check(Empty(ref empty) == 1 && empty == "", "null to empty");
        int native = Empty(ref empty);
        if (native != 2 || empty != null)
            Console.WriteLine($"native result {native}, managed length {empty?.Length ?? -1}");
        Check(native == 2 && empty == null, "empty to null");
        Populate(out box.Text, out value);
        Check(box.Text == "W" && value == "N", "multiple outputs");
    }

    static int Main()
    {
        Strings();
        return 100;
    }
}
