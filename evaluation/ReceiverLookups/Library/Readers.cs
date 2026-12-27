using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Receivers;

[Flags]
public enum Hooks { None = 0, Read = 1, Try = 2, Local = 4 }

public abstract class Reader
{
    private static readonly ConcurrentDictionary<Type, Hooks> Cache = new();
    public static int Misses;
    public readonly Hooks Detected;

    protected Reader() => Detected = Find(GetType());

    public virtual int Read(int key) => throw new InvalidOperationException();
    public int Read(string key) => throw new InvalidOperationException();
    protected virtual bool TryRead(int key, out int value) => throw new InvalidOperationException();

    static Hooks Find(Type type) => Cache.TryGetValue(type, out var hooks) ? hooks : Fill(type);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Hooks Fill(Type type) => Cache.GetOrAdd(type, static key =>
    {
        Misses++;
        return Probe(key);
    });

    // Only method identities are used. None of the queried bodies should run.
    static Hooks Probe(Type type)
    {
        const BindingFlags visible = BindingFlags.Public | BindingFlags.Instance;
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var read = type.GetMethod("Read", visible, null, [typeof(int)], null)!;
        var attempt = type.GetMethod("TryRead", hidden, null, [typeof(int), typeof(int).MakeByRefType()], null)!;
        if (read.ReflectedType != type || attempt.ReflectedType != type)
            throw new Exception("Incorrect reflected type");
        if (read.GetBaseDefinition().DeclaringType != typeof(Reader)
            || attempt.GetBaseDefinition().DeclaringType != typeof(Reader))
            throw new Exception("Missing base declaration");
        var hooks = read.DeclaringType != typeof(Reader) ? Hooks.Read : Hooks.None;
        if (attempt.DeclaringType != typeof(Reader)) hooks |= Hooks.Try;
        if (type.GetMethod("Read", visible | BindingFlags.DeclaredOnly, null, [typeof(int)], null) != null)
            hooks |= Hooks.Local;
        return hooks;
    }
}

public sealed class DefaultReader : Reader { }
public class Intermediate : Reader
{
    public override int Read(int key) => throw new InvalidOperationException();
}
public sealed class Inherited : Intermediate
{
    protected override bool TryRead(int key, out int value) => throw new InvalidOperationException();
}
public sealed class Direct : Reader
{
    public override int Read(int key) => throw new InvalidOperationException();
    public int Read(double key) => throw new InvalidOperationException();
    public int Other() => throw new InvalidOperationException();
}
public sealed class Dormant : Reader
{
    public override int Read(int key) => throw new InvalidOperationException();
}

public abstract class EmptyProbe
{
    public bool Missing() => GetType().GetMethod("Absent", BindingFlags.Instance |
        BindingFlags.Public | BindingFlags.DeclaredOnly) == null
        && GetType().GetMethod("??/", BindingFlags.Instance | BindingFlags.Public) == null;
}
public sealed class Empty : EmptyProbe { }

public class OtherReader
{
    private sealed class Cache
    {
        public static Hooks GetOrAdd(Type key, Func<Type, Hooks> ignored) => Hooks.None;
    }

    public Hooks Detect() => Cache.GetOrAdd(GetType(),
        static t => t.GetMethod("Read") == null ? Hooks.None : Hooks.Read);
    public int Read() => throw new InvalidOperationException();
}
