using System.Runtime.InteropServices;

static class Program
{
    private static int _checks;

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        ++_checks;
    }

    // Android SslStream creates the untyped handle and reads and disposes it via WeakGCHandle<T>.
    // Exercise both directions with the same live token. Exactly one alias owns cleanup.
    private static void RoundTrip(bool track, bool typedOwner)
    {
        object first = new(), next = new();
        var kind = track ? GCHandleType.WeakTrackResurrection : GCHandleType.Weak;
        nint token = typedOwner
            ? WeakGCHandle<object>.ToIntPtr(new WeakGCHandle<object>(first, track))
            : GCHandle.ToIntPtr(GCHandle.Alloc(first, kind));
        var typed = WeakGCHandle<object>.FromIntPtr(token);
        var untyped = GCHandle.FromIntPtr(token);
        try
        {
            Check(typed.TryGetTarget(out object? target) && target == first, "typed read");
            Check(untyped.Target == first, "untyped read");
            Check(typed.IsAllocated && untyped.IsAllocated &&
                WeakGCHandle<object>.ToIntPtr(typed) == token && GCHandle.ToIntPtr(untyped) == token, "token");

            typed.SetTarget(next);
            GC.Collect();
            Check(untyped.Target == next, "typed retarget");
            untyped.Target = null;
            Check(!typed.TryGetTarget(out target) && target is null, "untyped clear");
            untyped.Target = first;
            GC.Collect();
            Check(typed.TryGetTarget(out target) && target == first, "untyped retarget");
            typed.SetTarget(null!);
            Check(untyped.Target is null, "typed clear");
            typed.SetTarget(next);
            Check(untyped.Target == next, "restore before release");
        }
        finally
        {
            if (typedOwner) untyped.Free();
            else typed.Dispose();
            GC.KeepAlive(first);
            GC.KeepAlive(next);
        }
        Check(typedOwner ? !untyped.IsAllocated : !typed.IsAllocated, "release");
    }

    private static int Main()
    {
        try
        {
            RoundTrip(false, false);
            RoundTrip(false, true);
            RoundTrip(true, false);
            RoundTrip(true, true);
            Console.WriteLine("WeakHandles PASS " + _checks);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("WeakHandles FAIL after " + _checks + " checks. " + ex);
            return 1;
        }
    }
}
