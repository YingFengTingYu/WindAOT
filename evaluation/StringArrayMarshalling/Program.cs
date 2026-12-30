using System.Runtime.InteropServices;

internal static class Program
{
    private const string Library = "array_text";

    [DllImport(Library, EntryPoint = "inspect_auto", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Auto)]
    private static extern int AutoText(string? value, char marker);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct TextField
    {
        [MarshalAs(UnmanagedType.LPTStr)] public string? Text;
    }

    [DllImport(Library, EntryPoint = "inspect_text", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Auto)]
    private static extern int Text([MarshalAs(UnmanagedType.LPTStr)] string? value);

    [DllImport(Library, EntryPoint = "inspect_field", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Field([In] ref TextField field);

    [DllImport(Library, EntryPoint = "copy_text", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    [return: MarshalAs(UnmanagedType.LPTStr)]
    private static extern string? Copy([MarshalAs(UnmanagedType.LPTStr)] string? value);

    [DllImport(Library, EntryPoint = "fill_text", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern void Fill([MarshalAs(UnmanagedType.LPTStr)] out string? value);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Default(nint a, nint b, nint c,
        [MarshalAs(UnmanagedType.LPArray)] string?[]? values, int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int AnsiDefault(nint a, nint b, nint c,
        [MarshalAs(UnmanagedType.LPArray, SizeConst = 4)] string?[] values, int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Auto)]
    private static extern int Auto(nint a, nint b, nint c,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 4)] string?[] values, int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int EmptyOut(nint a, nint b, nint c,
        [Out, MarshalAs(UnmanagedType.LPArray)] string?[]? values, int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Ansi(nint a, nint b, nint c,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[]? values, int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int ForcedAnsi(nint a, nint b, nint c,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr, SizeParamIndex = 4)] string?[] values,
        int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int Wide(nint a, nint b, nint c,
        [MarshalAs(UnmanagedType.LPArray)] string?[] values, int count, int scalar);

    [DllImport(Library, EntryPoint = "inspect_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int ForcedWide(nint a, nint b, nint c,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeConst = 4)] string?[] values,
        int count, int scalar);

    [DllImport(Library, EntryPoint = "update_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FillWide([In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)]
        string?[] values, int count, int width);

    [DllImport(Library, EntryPoint = "update_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int FillAnsi([Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)]
        string?[] values, int count, int width);

    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
    }

    private static void CheckAllocators(string text)
    {
        // Exercise both MemberRefs and ldftn. Buffers must also be compatible
        // with the free/realloc methods called by the target CoreLib itself.
        Func<string?, nint> utf8 = Marshal.StringToCoTaskMemUTF8;
        Action<nint> release = Marshal.ZeroFreeCoTaskMemUTF8;
        Check(utf8(null) == 0, "null CoTaskMem");
        nint data = utf8(text);
        try { Check(Marshal.PtrToStringUTF8(data) == text, "UTF-8 delegate"); }
        finally { release(data); }

        // Cross the small-buffer cutoff in SpanHelpers.ClearWithoutReferences.
        release(utf8(new string('x', 8193)));
        var block = new byte[8195];
        Array.Fill(block, (byte)0x5a);
        block.AsSpan(1, 8193).Clear();
        Check(block[0] == 0x5a && block[^1] == 0x5a, "clear bounds");
        for (int i = 1; i < block.Length - 1; i++)
            Check(block[i] == 0, "clear contents");

        string narrow = OperatingSystem.IsWindows() ? "Az" : text;
        data = Marshal.StringToHGlobalAnsi(narrow);
        try
        {
            data = Marshal.ReAllocHGlobal(data, 256);
            Check(Marshal.PtrToStringAnsi(data) == narrow, "HGlobal Ansi");
        }
        finally { Marshal.ZeroFreeGlobalAllocAnsi(data); }

        data = Marshal.StringToCoTaskMemUni(text);
        try
        {
            data = Marshal.ReAllocCoTaskMem(data, 256);
            Check(Marshal.PtrToStringUni(data) == text, "CoTaskMem Unicode");
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(data); }
    }

    private static void Main(string[] args)
    {
        // NativeAOT and CoreCLR differ for a returned null UTF-16 pointer.
        // Keep a separately invocable observation of the exact value.
        if (args is ["--null-return"])
        {
            var value = Copy(null);
            Console.WriteLine(value is null ? "null" : $"length={value.Length}");
            return;
        }
        string?[] words = ["Az文字🐣", null, "", "en-US"];
        char marker = OperatingSystem.IsWindows() ? '文' : 'Q';
        Check(AutoText(words[0], marker) == 1 && AutoText(null, marker) == 0, "Auto string and char");
        CheckAllocators(words[0]!);
        var field = new TextField { Text = words[0] };
        Check(Text(words[0]) == 1 && Text(null) == 0 && Field(ref field) == 1, "LPTStr input");
        Check(Copy(words[0]) == words[0], "LPTStr return");
        Fill(out string? filled);
        Check(filled == words[0], "LPTStr output");
        const int scalar = 0x1f423;
        Check(Ansi(11, 22, 33, null, -1, scalar) == 10, "null");
        Check(Ansi(11, 22, 33, [], 0, scalar) == 20, "empty");
        Check(EmptyOut(11, 22, 33, null, -1, scalar) == 10, "null out");
        Check(EmptyOut(11, 22, 33, [], 0, scalar) == 20, "empty out");
        Check(Default(11, 22, 33, words, words.Length, scalar) == 30, "default charset");
        Check(AnsiDefault(11, 22, 33, words, words.Length, scalar) == 30, "Ansi default");
        Check(Auto(11, 22, 33, words, words.Length, scalar) == (OperatingSystem.IsWindows() ? 40 : 30), "Auto default");
        Check(Ansi(11, 22, 33, words, words.Length, scalar) == 30, "LPStr");
        Check(ForcedAnsi(11, 22, 33, words, words.Length, scalar) == 30, "LPStr overrides Unicode");
        Check(Wide(11, 22, 33, words, words.Length, scalar) == 40, "Unicode");
        Check(ForcedWide(11, 22, 33, words, words.Length, scalar) == 40, "LPWStr overrides Ansi");
        Console.WriteLine("LPArray input passed");

        for (int i = 0; i < 128; ++i)
        {
            string?[] update = ["保留", null];
            Check(FillWide(update, 2, 2) == 1, "in/out input");
            string?[] output = ["ignored", "ignored"];
            Check(FillAnsi(output, 2, 0) == 1, "out input");
            if ((i & 15) == 0) GC.Collect();
            Check(update[0] == "保留" && update[1] == "回写🐣", "LPWStr write-back");
            Check(output[0] is null && output[1] == "edited", "LPStr write-back");
        }
        Console.WriteLine("LPArray write-back passed");
    }
}
