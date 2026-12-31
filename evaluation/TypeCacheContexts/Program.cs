using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Green { }
sealed class Blue { }

public sealed class Record<T>
{
    public T? Value { get; set; }
    public Type Kind() => typeof(T);
    public T[] Copy() => new T[1];
}

static class Inspector<T>
{
    public static bool CheckCopy(Access<T> source, object target)
    {
        var method = source.Metadata.GetDeclaredMethod("Copy");
        return method != null && method.Invoke(target, null) is T[] { Length: 1 };
    }
}

public sealed class Access<T>
{
    public readonly Type Kind;
    public readonly TypeInfo Metadata;

    public Access(Type definition)
    {
        Kind = definition == typeof(Record<>) ? typeof(Record<>).MakeGenericType(typeof(T))
            : typeof(List<>).MakeGenericType(typeof(T));
        Metadata = Kind.GetTypeInfo();
    }

    public object Create() => Activator.CreateInstance(Kind)!;
    public Type Read(object obj) => (Type)Metadata.GetDeclaredMethod("Kind")!.Invoke(obj, null)!;
    public void Write(object obj, T value) => Metadata.GetDeclaredProperty("Value")!.SetValue(obj, value);
    public T Value(object obj) => (T)Metadata.GetDeclaredProperty("Value")!.GetValue(obj)!;
    public void Append(object obj, T value) => Metadata.GetDeclaredMethod("Add")!.Invoke(obj, new object?[] { value });
    public int Size(object obj) => (int)Metadata.GetDeclaredProperty("Count")!.GetValue(obj)!;

    // An explicit different owner must not inherit the reader's argument.
    public Type Foreign(Access<string> other) => other.Kind;
}

static class Program
{
    private static Type current = typeof(Record<Green>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Replace(Type type) => current = type;

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Verify<T>(T value)
    {
        var own = new Access<T>(typeof(Record<>));
        object record = own.Create();
        Check(own.Read(record) == typeof(T), "method");
        Check(Inspector<T>.CheckCopy(own, record), "aligned owner parameter");
        own.Write(record, value);
        Check(ReferenceEquals(own.Value(record), value), "property");
        var sequence = new Access<T>(typeof(List<>));
        var items = sequence.Create();
        sequence.Append(items, value);
        Check(sequence.Size(items) == 1, "framework list");
        var other = new Access<string>(typeof(Record<>));
        Check(own.Foreign(other) == typeof(Record<string>), "foreign owner");
    }

    static int Main()
    {
        Verify(new Green());
        Verify(new Blue());
        Check(Activator.CreateInstance(current) is Record<Green>, "initial field");
        Replace(typeof(Record<Blue>));
        Check(Activator.CreateInstance(current) is Record<Blue>, "runtime assignment");
        return 100;
    }
}
