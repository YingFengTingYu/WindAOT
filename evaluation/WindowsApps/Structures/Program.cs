using System;
using System.Runtime.InteropServices;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;

internal static unsafe class Program
{
#if INVALID_PACK
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
#endif
    private struct Point
    {
#if INVALID_SHAPE
        public int X;  // Same size as float, different ABI.
#else
        public float X;
#endif
        public float Y;
    }

    private struct Rect
    {
        public float X, Y, Width, Height;
    }

    private struct Duration
    {
        public long Ticks;
    }

    [WinRTMethod("Windows.Foundation.IPropertyValueStatics", "CreatePoint")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_CreatePoint", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreatePoint(nint factory, Point value, nint* result);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "GetPoint")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_GetPoint", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetPoint(nint value, Point* result);

    [WinRTMethod("Windows.Foundation.IPropertyValueStatics", "CreateRect")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_CreateRect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreateRect(nint factory, Rect value, nint* result);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "GetRect")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_GetRect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetRect(nint value, Rect* result);

    [WinRTMethod("Windows.Foundation.IPropertyValueStatics", "CreateTimeSpan")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_CreateTimeSpan", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreateTimeSpan(nint factory, Duration value, nint* result);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "GetTimeSpan")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_GetTimeSpan", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetTimeSpan(nint value, Duration* result);

    [WinRTMethod("Windows.Foundation.IPropertyValueStatics", "CreateGuid")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_CreateGuid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreateGuid(nint factory, Guid value, nint* result);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "GetGuid")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_GetGuid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetGuid(nint value, Guid* result);

    [WinRTMethod("Windows.Foundation.IPropertyValueStatics", "CreatePointArray")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_CreatePointArray", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreatePointArray(nint factory, uint count, Point* value, nint* result);

    [WinRTMethod("Windows.Foundation.IPropertyValue", "GetPointArray")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_GetPointArray", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetPointArray(nint value, uint* count, Point** result);

    private static int RoundTrip(nint factory)
    {
        nint value = 0;
        try
        {
            Point point = new Point { X = -13, Y = 7.75f };
            Check(CreatePoint(factory, point, &value));
            Point* guarded = stackalloc Point[3];
            guarded[0] = guarded[2] = new Point { X = 77, Y = 39 };
            Check(GetPoint(value, guarded + 1));
            if (guarded[0].Y != 39 || guarded[2].X != 77 ||
                guarded[1].X != point.X || guarded[1].Y != point.Y) return 1;
            Release(value);
            value = 0;

            Rect rect = new Rect { X = 9.25f, Y = -11, Width = 192.5f, Height = 40 };
            Check(CreateRect(factory, rect, &value));
            Rect result;
            Check(GetRect(value, &result));
            if (result.X != rect.X || result.Y != rect.Y ||
                result.Width != rect.Width || result.Height != rect.Height) return 2;
            Release(value);
            value = 0;

            Duration span = new Duration { Ticks = -0x112233445566778L }, duration;
            Check(CreateTimeSpan(factory, span, &value));
            Check(GetTimeSpan(value, &duration));
            if (duration.Ticks != span.Ticks) return 3;
            Release(value);
            value = 0;

            Guid guid = new Guid(0x11223344, 0x5566, 0x7700, 0x89, 0xab, 0xcd, 0xef, 1, 2, 3, 4), actual;
            Check(CreateGuid(factory, guid, &value));
            Check(GetGuid(value, &actual));
            return actual == guid ? 0 : 4;
        }
        finally { Release(value); }
    }

    private static int Points(nint factory)
    {
        nint value = 0;
        Point* result = null;
        try
        {
            Point* input = stackalloc Point[3];
            for (int i = 0; i < 3; ++i)
                input[i] = new Point { X = i * 11, Y = i - 4.5f };
            Check(CreatePointArray(factory, 3, input, &value));
            uint count = 0;
            Check(GetPointArray(value, &count, &result));
            if (count != 3 || result == null) return 5;
            for (int i = 0; i < count; ++i)
                if (input[i].X != result[i].X || input[i].Y != result[i].Y) return 6;
            return 0;
        }
        finally
        {
            FreeArray((nint)result);
            Release(value);
        }
    }

    private static int Main()
    {
        nint factory = GetFactory("Windows.Foundation.PropertyValue");
        try
        {
            int result = RoundTrip(factory);
            if (result != 0) return result;
            Console.WriteLine("PASS WinRT Point Rect TimeSpan Guid");
            result = Points(factory);
            if (result != 0) return result;
            Console.WriteLine("PASS WinRT Point array");
            return 0;
        }
        finally { Release(factory); }
    }
}
