using System;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

class First;
sealed class Derived : First;
sealed class Second;
enum Flag { Value }
enum State { Value }

abstract class Target
{
    public readonly Type Parent;
    protected Target(Type type, int guard)
    {
        if (guard != 17) throw new Exception("Lost trailing parameter.");
        Parent = type;
    }
}

sealed class Target<T> : Target
{
    public readonly Type Child = typeof(T);
    public Target() : base(typeof(T), 17) { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Matches(Type? candidate) => candidate == typeof(T);
}

sealed class Trap : System.Reflection.TypeDelegator
{
    public Trap() : base(typeof(First)) { }
    public override bool Equals(Type? other) => throw new Exception("Unexpected virtual equality.");
}

sealed class Converter<T> : JsonConverter<T>
{
    // Called by the JsonConverter<T> constructor before this derived constructor runs.
    public Type? Seen;
    public override bool HandleNull { get { Seen = Type; return false; } }
    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        => throw new NotSupportedException();
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        => throw new NotSupportedException();
}

static class Program
{
    static Type? source, destination;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Reject(Type? from, Type to)
    {
        source = from;
        destination = to;
        throw new InvalidCastException();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T Read<T>(object? value)
    {
        if (value is null)
        {
            if (default(T) is not null) Fail(value);
            return default!;
        }
        if (value is T item) return item;
        Fail(value);
        return default!;

        static void Fail(object? input)
        {
            if (input is null) Reject(null, typeof(T));
            else Reject(input.GetType(), typeof(T));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T Write<T>(object? value)
    {
        if (default(T) is not null && value is null) Reject(null, typeof(T));
        return (T)value!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Different<T>(Type? other) => typeof(T) != other;

    // An erased parameter and a compound token must retain the old guards.
    static void Erased(object value) => destination = (Type)value;
    static void Save(Type value) => destination = value;
    static void ViaObject<T>() => Erased(typeof(T));
    static void ViaArray<T>() => Save(typeof(T[]));

    static void Check<T>(object? wrong, Type? from, Type expected)
    {
        var target = new Target<T>();
        if (target.Parent != expected || target.Child != expected || !target.Matches(expected)
            || target.Matches(from) || target.Matches(null) || Different<T>(expected)
            || !Different<T>(from) || !Different<T>(null))
            throw new Exception("A constructor or comparison lost the type.");
        source = destination = null;
        try { Read<T>(wrong); throw new Exception("Read accepted an invalid value."); }
        catch (InvalidCastException) { }
        if (source != from || destination != expected) throw new Exception("Wrong read failure.");
        destination = null;
        ViaObject<T>();
        if (destination != expected) throw new Exception("Wrong object argument.");
        var converter = new Converter<T>();
        if (converter.Type != expected || converter.Seen != expected
            || !converter.CanConvert(expected) || converter.CanConvert(from!))
            throw new Exception("JsonConverter<T> lost the type.");
    }

    static void NullWrite<T>(Type expected)
    {
        destination = null;
        try { Write<T>(null); throw new Exception("Write accepted null."); }
        catch (InvalidCastException) { }
        if (destination != expected) throw new Exception("Wrong write failure.");
    }

    static void Main()
    {
        Check<First>(new Second(), typeof(Second), typeof(First));
        Check<Second>(new First(), typeof(First), typeof(Second));
        Check<First[]>(new Second[0], typeof(Second[]), typeof(First[]));
        Check<Flag>(State.Value, typeof(State), typeof(Flag));
        Check<State>(null, null, typeof(State));
        Check<Flag?>(new Second(), typeof(Second), typeof(Flag?));
        NullWrite<Flag>(typeof(Flag));
        NullWrite<State>(typeof(State));
        var derived = new Derived();
        if (Read<First>(derived) != derived || Write<First>(derived) != derived
            || Read<First>(null) != null || Write<Second>(null) != null
            || Read<Flag?>(null).HasValue || Write<Flag?>(null).HasValue
            || Read<Flag>(Flag.Value) != Flag.Value)
            throw new Exception("Incorrect cast or null handling.");
        ViaArray<First>();
        if (destination != typeof(First[])) throw new Exception("First array type.");
        ViaArray<Second>();
        if (destination != typeof(Second[])) throw new Exception("Second array type.");
        var custom = new Trap();
        if (new Target<First>().Matches(custom) || !Different<First>(custom))
            throw new Exception("A delegated Type compared equal to a runtime Type.");
        Console.WriteLine("Shared type consumers passed");
    }
}
