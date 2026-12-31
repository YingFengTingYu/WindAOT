using System;
using System.Runtime.InteropServices;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;

internal static unsafe class Program
{
    [WinRTMethod("Windows.Foundation.IPropertyValueStatics", "CreateStringArray")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_strings", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Box(nint factory, uint count, nint* strings, nint* value);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "get_Type")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_kind", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Kind(nint value, int* type);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "GetStringArray")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_unbox", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Unbox(nint value, uint* count, nint** strings);

    [WinRTMethod("Windows.Storage.Streams.IDataWriter", "WriteBytes")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_write", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Write(nint writer, uint count, byte* bytes);

    [WinRTMethod("Windows.Storage.Streams.IDataWriter", "DetachBuffer")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_detach", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Detach(nint writer, nint* buffer);

    [WinRTMethod("Windows.Storage.Streams.IDataReaderStatics", "FromBuffer")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_reader", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int FromBuffer(nint factory, nint buffer, nint* reader);

    [WinRTMethod("Windows.Storage.Streams.IDataReader", "ReadBytes")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_read", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Read(nint reader, uint count, byte* bytes);

    private static int Strings()
    {
        const string text = "风\0\U0001F343";
        nint factory = GetFactory("Windows.Foundation.PropertyValue");
        nint value = 0;
        nint* output = null;
        uint length = 0;
        try
        {
            nint* input = stackalloc nint[2];
            input[0] = CreateString(text);
            input[1] = 0;
            try { Check(Box(factory, 2, input, &value)); }
            finally { DeleteString(input[0]); }
            int type;
            Check(Kind(value, &type));
            if (type != 1036) return 1; // PropertyType.StringArray
            Check(Unbox(value, &length, &output));
            Release(value);
            value = 0;
            if (length != 2 || output == null || ReadString(output[0]) != text || ReadString(output[1]) != "") return 2;
            return 0;
        }
        finally
        {
            if (output != null)
            {
                for (uint i = 0; i < length; ++i) DeleteString(output[i]);
                FreeArray((nint)output);
            }
            Release(value);
            Release(factory);
        }
    }

    private static int Bytes()
    {
        nint writer = Activate("Windows.Storage.Streams.DataWriter");
        nint factory = 0, buffer = 0, reader = 0;
        try
        {
            byte* input = stackalloc byte[] { 0, 1, 127, 255 };
            Check(Write(writer, 4, input));
            Check(Detach(writer, &buffer));
            factory = GetFactory("Windows.Storage.Streams.DataReader");
            Check(FromBuffer(factory, buffer, &reader));
            byte* output = stackalloc byte[] { 55, 2, 2, 2, 2, 88 };
            Check(Read(reader, 4, output + 1));
            if (output[0] != 55 || output[5] != 88) return 3;
            for (int i = 0; i < 4; ++i)
                if (output[i + 1] != input[i]) return 4;
            return 0;
        }
        finally
        {
            Release(reader);
            Release(factory);
            Release(buffer);
            Release(writer);
        }
    }

    private static int Main()
    {
        int rc = Strings();
        if (rc != 0) return rc;
        Console.WriteLine("PASS WinRT HSTRING array and enum");
        rc = Bytes();
        if (rc != 0) return rc;
        Console.WriteLine("PASS WinRT byte array and guard bytes");
        return 0;
    }
}
