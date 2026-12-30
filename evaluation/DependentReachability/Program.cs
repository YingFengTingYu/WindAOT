using System.Runtime;
using System.Runtime.CompilerServices;

sealed class Node
{
    internal Node? Next;
}

static class Program
{
    static DependentHandle cycle, first, second, detached, replaced, literal;
    static readonly ConditionalWeakTable<Node, Node> table = new();
    static Node? root;
    static WeakReference cycleKey = null!, cycleValue = null!, middle = null!, tail = null!,
        keyInTable = null!, valueInTable = null!, dead = null!, old = null!, current = null!, orphan = null!;

    static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Populate()
    {
        var key = new Node();
        var value = new Node { Next = key };
        cycle = new DependentHandle(key, value);
        cycleKey = new WeakReference(key);
        cycleValue = new WeakReference(value);

        key = new Node();
        value = new Node { Next = key };
        table.Add(key, value);
        keyInTable = new WeakReference(key);
        valueInTable = new WeakReference(value);

        root = new Node();
        var mid = new Node();
        var end = new Node { Next = root };
        // Register in the order that requires a second marking pass for a LIFO scan.
        first = new DependentHandle(root, new Node { Next = mid });
        second = new DependentHandle(mid, end);
        middle = new WeakReference(mid);
        tail = new WeakReference(end);

        var previous = new Node();
        old = new WeakReference(previous);
        replaced = new DependentHandle(root, previous);
        var next = new Node { Next = root };
        current = new WeakReference(next);
        replaced.Dependent = next;

        var solo = new Node();
        detached = new DependentHandle(new Node(), solo);
        orphan = new WeakReference(solo);
        dead = new WeakReference(new Node());
        literal = new DependentHandle("permanent", new Node());
    }

    static void Collect()
    {
        for (int i = 0; i < 5; ++i)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    static void RunThread(ThreadStart action)
    {
        var thread = new Thread(action);
        thread.Start();
        thread.Join();
    }

    static void VerifyChain()
    {
        var pair = second.TargetAndDependent;
        Check(middle.IsAlive && tail.IsAlive && pair.Target == ((Node)first.Dependent!).Next
            && ((Node)pair.Dependent!).Next == root, "conditional transitive reachability");
        Check(!old.IsAlive && current.IsAlive && replaced.Dependent == current.Target, "replacement");
        Check(literal.Target == (object)"permanent" && literal.Dependent is Node, "image or interned key");
    }

    static void Local()
    {
        object target = new Node(), value = new Node();
        var local = new DependentHandle(target, value);
        Check(local.IsAllocated && local.Target == target && local.Dependent == value, "local constructor");
        var copy = local;
        local.Target = null;
        var pair = copy.TargetAndDependent;
        Check(pair.Target == null && pair.Dependent == null, "cleared snapshot");
        local.Dispose();
        local.Dispose();
        Check(!local.IsAllocated, "dispose");
        try { _ = local.Dependent; throw new Exception("disposed read"); }
        catch (InvalidOperationException) { Check(true, "disposed guard"); }
        var empty = new DependentHandle(null, value);
        Check(empty.IsAllocated && empty.TargetAndDependent == (null, null), "null key");
        empty.Dispose();
        GC.KeepAlive(target);
    }

    static void ManyHandles()
    {
        const int Count = 8192;
        var keys = new Node[Count];
        var handles = new DependentHandle[Count];
        for (int i = 0; i < Count; ++i)
        {
            keys[i] = new Node();
            handles[i] = new DependentHandle(keys[i], new Node { Next = keys[i] });
        }
        Collect();
        for (int i = 0; i < Count; ++i)
        {
            var pair = handles[i].TargetAndDependent;
            if (pair.Target != keys[i] || ((Node)pair.Dependent!).Next != keys[i])
                throw new Exception("live key lost its dependent");
            handles[i].Dispose();
        }
        Collect();
        Check(!handles[Count - 1].IsAllocated, "many simultaneous dependent roots");
        GC.KeepAlive(keys);
    }

    static readonly Node target = new(), left = new(), right = new();
    static DependentHandle shared;
    static volatile bool reading;

    static void Mutate()
    {
        while (!reading) Thread.Yield();
        for (int i = 0; i < 12000; ++i)
            shared.Dependent = (i & 1) == 0 ? left : right;
        shared.Target = null;
    }

    static void Race()
    {
        shared = new DependentHandle(target, left);
        var worker = new Thread(Mutate);
        worker.Start();
        reading = true;
        for (int i = 0; i < 12000; ++i)
        {
            var p = shared.TargetAndDependent;
            if (p.Target == null ? p.Dependent != null : p.Target != target || (p.Dependent != left && p.Dependent != right))
                throw new Exception("torn pair");
            if (i % 3000 == 0) GC.Collect();
        }
        worker.Join();
        Check(shared.TargetAndDependent == (null, null), "paired read during replacement and clear");
        shared.Dispose();
    }

    static int Main()
    {
        Local();
        // A terminated worker keeps stale conservative stack roots out of the oracle.
        RunThread(Populate);
        Collect();
        Check(!dead.IsAlive, "control collected");
        RunThread(VerifyChain);
        Check(!cycleKey.IsAlive && !cycleValue.IsAlive && cycle.TargetAndDependent == (null, null),
            "dependent cannot root its own key");
        Check(!keyInTable.IsAlive && !valueInTable.IsAlive, "conditional weak table cycle");
        Check(detached.IsAllocated && detached.Target == null && !orphan.IsAlive, "orphan dependent collected");
        root = null;
        Collect();
        Check(!middle.IsAlive && !tail.IsAlive && !current.IsAlive, "no external root for chain");
        Check(first.TargetAndDependent == (null, null) && second.TargetAndDependent == (null, null),
            "dead chain snapshots");
        cycle.Dispose();
        first.Dispose();
        second.Dispose();
        detached.Dispose();
        replaced.Dispose();
        literal.Dispose();
        GC.KeepAlive(table);
        ManyHandles();
        Race();
        return 100;
    }
}
