using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

static class Program
{
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateEventW(nint attributes, bool manualReset, bool initialState, string name);

    static void Check(bool valid, string message)
    {
        if (!valid) throw new Exception(message);
    }

    static void Main()
    {
        using (var empty = new SafeWaitHandle())
            Check(!empty.IsClosed && empty.IsInvalid && empty.DangerousGetHandle() == 0, "empty handle");
        string name = @"Local\WindAOT:mutex:" + Guid.NewGuid().ToString("N");
        using (var first = new Mutex(false, name, out bool created))
        using (var second = new Mutex(false, name, out bool duplicate))
        {
            Check(created && !duplicate, "CreateMutexExW last error");
            SafeWaitHandle safe = first.SafeWaitHandle;
            Check(!safe.IsInvalid && safe.DangerousGetHandle() != 0, "out marshaller");
            Check(first.WaitOne(0), "first owner");
            try
            {
                bool entered = true;
                var thread = new Thread(() =>
                {
                    entered = second.WaitOne(0);
                    if (entered) second.ReleaseMutex();
                });
                thread.Start();
                thread.Join();
                Check(!entered, "mutex aliases");
            }
            finally { first.ReleaseMutex(); }
            Check(second.WaitOne(1000), "second owner");
            second.ReleaseMutex();
            Console.WriteLine("Named mutex acquired and released");
        }

        using (var owner = new Mutex(false, name, out bool created))
        {
            Check(created, "leaked handle");
            SafeHandle borrowed = owner.SafeWaitHandle;
            bool added = false;
            borrowed.DangerousAddRef(ref added);
            try
            {
                Check(added, "borrow");
                owner.Dispose();
                using var again = new Mutex(false, name, out bool fresh);
                Check(!fresh, "premature close");
            }
            finally { if (added) borrowed.DangerousRelease(); }
        }

        using (var collision = new SafeWaitHandle(CreateEventW(0, true, false, name), true))
        {
            Check(!collision.IsInvalid, "mutex not released");
            try
            {
                using var unexpected = new Mutex(false, name);
                throw new Exception("event and mutex aliased");
            }
            catch (WaitHandleCannotBeOpenedException) { }
        }
        Console.WriteLine("Named mutex lifetime and collision passed");
    }
}
