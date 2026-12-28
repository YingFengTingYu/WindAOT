using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;

static class Program
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Invalid(Action action)
    {
        try { action(); throw new Exception("invalid handle accepted"); }
        catch (InvalidOperationException) { }
    }

    static void Main()
    {
        object owner = new object();
        var handle = GCHandle.Alloc(owner);
        var copy = GCHandle.FromIntPtr(GCHandle.ToIntPtr(handle));
        var other = GCHandle.Alloc(owner);
        try
        {
            Check(handle.Equals(copy) && handle == copy && handle != other && !handle.Equals(other), "identity");
            Check(handle.Equals((object)copy) && !handle.Equals(owner) && !handle.Equals(null), "box");
            var set = new HashSet<GCHandle> { handle, copy, other };
            Check(set.Count == 2 && set.Remove(copy) && !set.Contains(handle), "set");
        }
        finally { handle.Free(); other.Free(); }
        Check(handle.Equals(default(GCHandle)), "zero");
        var a = new object();
        var b = new object();
        var dependent = new DependentHandle(owner, a);
        var snapshot = dependent;
        Check(dependent.Target == owner && dependent.Dependent == a, "initial");
        dependent.Dependent = b;
        GC.Collect();
        var pair = snapshot.TargetAndDependent;
        Check(pair.Target == owner && pair.Dependent == b, "paired");
        Invalid(() => dependent.Target = new object());
        dependent.Target = null;
        var cleared = snapshot.TargetAndDependent;
        Check(cleared.Target == null && cleared.Dependent == null, "cleared pair");
        Console.WriteLine(dependent.Dependent == null);
        dependent.Dispose();
        Check(!dependent.IsAllocated, "free");
        Invalid(() => _ = dependent.Target);
        Invalid(() => _ = dependent.Dependent);
        Invalid(() => _ = dependent.TargetAndDependent);
        Invalid(() => dependent.Dependent = b);
        Invalid(() => dependent.Target = null);
        GC.KeepAlive(owner);
        Console.WriteLine("Handle access passed");

        var slot = Thread.AllocateDataSlot();
        var named = Thread.AllocateNamedDataSlot("probe");
        try
        {
            Check(ReferenceEquals(named, Thread.GetNamedDataSlot("probe")), "slot identity");
            Thread.SetData(slot, a);
            Thread.SetData(named, b);
            bool isolated = false;
            var worker = new Thread(() =>
            {
                isolated = Thread.GetData(slot) == null && Thread.GetData(named) == null;
                Thread.SetData(slot, b);
                isolated &= Thread.GetData(slot) == b;
            });
            worker.Start();
            Check(worker.Join(5000) && isolated && Thread.GetData(slot) == a && Thread.GetData(named) == b, "thread data");
        }
        finally { Thread.FreeNamedDataSlot("probe"); }
        var calendars = CultureInfo.InvariantCulture.OptionalCalendars;
        Check(calendars.Length == 1 && calendars[0] is GregorianCalendar, "invariant calendar");
        Console.WriteLine("Thread slots and calendar passed");
    }
}
