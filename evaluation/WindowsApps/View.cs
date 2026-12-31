// Loaded by Activate.ps1 for a single, package-verified interactive process.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

public sealed class WindView
{
    const string Core = "Windows.UI.Core.CoreWindow";
    const string Frame = "ApplicationFrameWindow";
    const uint GA_ROOT = 2, DWMWA_CLOAKED = 14, WM_SYSCOMMAND = 0x112, SC_CLOSE = 0xf060;
    const uint PW_CLIENTONLY = 1, PW_RENDERFULLCONTENT = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    static readonly IntPtr PerMonitorV2 = new IntPtr(-4);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attr, out int value, uint size);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);

    readonly Process process;
    public int Pid { get { return process.Id; } }
    public string Package { get; private set; }
    public string LocalState { get; private set; }
    public string Out { get; private set; }
    public IntPtr Hwnd { get; private set; }
    public bool FrameHosted { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    WindView(Process verified, IntPtr hwnd, string package, string local, string output)
    {
        process = verified;
        Hwnd = hwnd;
        Package = package;
        LocalState = local;
        Out = output;
    }

    static string ClassName(IntPtr hwnd)
    {
        var name = new StringBuilder(128);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    static IEnumerable<IntPtr> Windows(IntPtr parent, string cls)
    {
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(parent, h, cls, null)) != IntPtr.Zero) yield return h;
    }

    // A CoreWindow may be top-level or reparented under ApplicationFrameHost.
    // Capture only the application's client area, never the frame or desktop.
    public static WindView Find(Process verified, string package, string local, string output)
    {
        var parents = new List<IntPtr> { IntPtr.Zero };
        parents.AddRange(Windows(IntPtr.Zero, Frame));
        foreach (var parent in parents)
        foreach (var hwnd in Windows(parent, Core))
        {
            var view = new WindView(verified, hwnd, package, local, output);
            if (view.Visible()) return view;
        }
        return null;
    }

    bool Visible()
    {
        var old = SetThreadDpiAwarenessContext(PerMonitorV2);
        try { return VisibleInPixels(); }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    bool VisibleInPixels()
    {
        uint pid;
        if (GetWindowThreadProcessId(Hwnd, out pid) == 0 || pid != Pid || process.HasExited ||
            ClassName(Hwnd) != Core || !IsWindowVisible(Hwnd)) return false;
        IntPtr root = GetAncestor(Hwnd, GA_ROOT);
        int cloaked;
        Rect rect;
        if (root == IntPtr.Zero || (root != Hwnd && ClassName(root) != Frame) || IsIconic(root) ||
            DwmGetWindowAttribute(root, DWMWA_CLOAKED, out cloaked, 4) != 0 || cloaked != 0 ||
            !GetClientRect(Hwnd, out rect) || rect.Right <= 0 || rect.Bottom <= 0) return false;
        FrameHosted = root != Hwnd;
        Width = rect.Right;
        Height = rect.Bottom;
        return true;
    }

    public void AssertVisible()
    {
        if (!Visible()) throw new InvalidOperationException("The verified CoreWindow is no longer visible.");
    }

    public string RequestClose()
    {
        if (!Visible()) return null;
        IntPtr root = GetAncestor(Hwnd, GA_ROOT);
        if (FrameHosted)
        {
            // Sending WM_CLOSE directly to a hosted CoreWindow bypasses the
            // frame's lifecycle handling. Require its exclusive app child.
            uint host;
            if (ClassName(root) != Frame || GetWindowThreadProcessId(root, out host) == 0) return null;
            using (var owner = Process.GetProcessById((int)host))
            {
                var path = Path.Combine(Environment.SystemDirectory, "ApplicationFrameHost.exe");
                if (!String.Equals(owner.MainModule.FileName, path, StringComparison.OrdinalIgnoreCase)) return null;
                var children = new List<IntPtr>(Windows(root, Core));
                if (children.Count != 1 || children[0] != Hwnd || owner.HasExited) return null;
            }
        }
        else if (root != Hwnd) return null;
        if (!Visible() || GetAncestor(Hwnd, GA_ROOT) != root ||
            !PostMessage(root, WM_SYSCOMMAND, new IntPtr(SC_CLOSE), IntPtr.Zero)) return null;
        return FrameHosted ? Frame : Core;
    }

    public object Capture(bool after)
    {
        // PrintWindow is synchronous. Keep a hung UI from blocking package cleanup.
        AssertVisible();
        int width = Width, height = Height;
        var job = Task.Run(() => {
            using (var bmp = new Bitmap(width, height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr dc = g.GetHdc();
                    var old = SetThreadDpiAwarenessContext(PerMonitorV2);
                    try
                    {
                        AssertVisible();
                        if (!PrintWindow(Hwnd, dc, PW_CLIENTONLY | PW_RENDERFULLCONTENT))
                            throw new InvalidOperationException("PrintWindow failed for the verified CoreWindow.");
                    }
                    finally
                    {
                        if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old);
                        g.ReleaseHdc(dc);
                    }
                }
                var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, bmp.PixelFormat);
                var pixels = new int[width * height];
                try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
                finally { bmp.UnlockBits(data); }
                var colors = new HashSet<int>();
                for (int i = 0; i < pixels.Length; i++) colors.Add(pixels[i] &= 0xffffff);
                var bytes = new byte[pixels.Length * 4];
                Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                string file = after ? "view-after.png" : "view.png";
                bmp.Save(Path.Combine(Out, file), ImageFormat.Png);
                return new { file, width, height, colors = colors.Count, bgrxSha256 = hash };
            }
        });
        if (!job.Wait(5000)) throw new TimeoutException("CoreWindow capture timed out.");
        return job.Result;
    }
}
