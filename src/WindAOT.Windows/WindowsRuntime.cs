using System;
using System.Runtime.InteropServices;

namespace WindAOT.Windows;

/// <summary>Bind an exact Cdecl __Internal import to an IInspectable interface method
/// in the selected SDK's Windows.winmd. The first argument is a borrowed interface
/// pointer. The return is an HRESULT and non-void results use a trailing pointer.
/// Define raw structures in the same assembly as their imports, using sequential
/// layout, default packing and blittable fields in WinMD order.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WinRTMethodAttribute(string interfaceName, string methodName) : Attribute
{
    public string InterfaceName { get; } = interfaceName;
    public string MethodName { get; } = methodName;
}

/// <summary>Raw WinRT ownership primitives. Each successful GetFactory, Activate
/// or returned interface needs one Release. Each owned HSTRING needs one DeleteString.</summary>
public static unsafe class WindowsRuntime
{
    public static nint GetFactory(string name) => Get(name, 0);
    public static nint Activate(string name) => Get(name, 1);

    private static nint Get(string name, int activate)
    {
        nint result;
        fixed (char* text = name)
            Check(GetObject(text, name.Length, activate, &result));
        return result;
    }

    public static nint CreateString(string value)
    {
        nint result;
        fixed (char* text = value)
            Check(NewString(text, value.Length, &result));
        return result;
    }

    public static string ReadString(nint value)
    {
        int length;
        char* data = (char*)Buffer(value, &length);
        return length == 0 ? string.Empty : new string(data, 0, length);
    }

    public static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [DllImport("__Internal", EntryPoint = "windaot_winrt_object", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetObject(char* text, int length, int activate, nint* result);

    [DllImport("__Internal", EntryPoint = "windaot_winrt_string", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int NewString(char* text, int length, nint* result);

    [DllImport("__Internal", EntryPoint = "windaot_winrt_buffer", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint Buffer(nint value, int* length);

    [DllImport("__Internal", EntryPoint = "windaot_winrt_delete", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    public static extern void DeleteString(nint value);

    [DllImport("__Internal", EntryPoint = "windaot_winrt_release", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Release(nint instance);

    /// <summary>Free a WinRT ReceiveArray buffer after releasing any owned
    /// HSTRING or interface elements. Never pass a caller-owned buffer.</summary>
    [DllImport("__Internal", EntryPoint = "windaot_winrt_free_array", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FreeArray(nint buffer);
}

/// <summary>Fixed-size Direct3D back buffer, stretched to the CoreWindow.
/// Submit opaque BGRA8 rows from a single rendering thread.</summary>
public static unsafe class WindowsSurface
{
    public static void GetSize(out int width, out int height)
    {
        int w, h;
        WindowsRuntime.Check(Size(&w, &h));
        width = w;
        height = h;
    }

    public static void Present(byte[] pixels, int stride)
    {
        fixed (byte* data = pixels)
            WindowsRuntime.Check(Submit(data, pixels.Length, stride));
    }

    [DllImport("__Internal", EntryPoint = "windaot_windows_size", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Size(int* width, int* height);

    [DllImport("__Internal", EntryPoint = "windaot_windows_present", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Submit(byte* data, int length, int stride);
}
