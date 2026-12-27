using System.Reflection;

abstract class Parent
{
    public abstract U Echo<U>(U value);
}

sealed class Subject<T> : Parent
{
    public T? Field;
    public int Count { get; private set; }
    public event Action<T>? Changed;

    public void Set(T value)
    {
        Field = value;
        Count++;
        Changed?.Invoke(value);
    }

    public override U Echo<U>(U value) => value;
}

static class Program
{
    static int Token(MemberInfo member, int table)
    {
        int value = member.MetadataToken;
        if ((value >> 24) != table || (value & 0x00ffffff) == 0)
            throw new Exception("Definition token has the wrong table or row.");
        return value;
    }

    static void Check(MemberInfo a, MemberInfo b, int table)
    {
        if (Token(a, table) != Token(b, table) || a.DeclaringType == b.DeclaringType)
            throw new Exception("Closed member definition or declaring type mismatch.");
    }

    static void Main()
    {
        var a = typeof(Subject<string>);
        var b = typeof(Subject<object>);
        if (Token(a, 2) != Token(b, 2) || Token(a, 2) == Token(typeof(Parent), 2))
            throw new Exception("Incorrect TypeDef token.");
        Check(a.GetConstructor(Type.EmptyTypes)!, b.GetConstructor(Type.EmptyTypes)!, 6);
        Check(a.GetField("Field")!, b.GetField("Field")!, 4);
        Check(a.GetProperty("Count")!, b.GetProperty("Count")!, 0x17);
        Check(a.GetEvent("Changed")!, b.GetEvent("Changed")!, 0x14);
        Check(a.GetMethod("Set")!, b.GetMethod("Set")!, 6);
        var first = a.GetMethod("Echo")!.MakeGenericMethod(typeof(int));
        var second = b.GetMethod("Echo")!.MakeGenericMethod(typeof(int));
        Check(first, second, 6);
        if (Token(first, 6) == Token(a.GetMethod("Set")!, 6)
            || Token(first, 6) == Token(typeof(Parent).GetMethod("Echo")!, 6))
            throw new Exception("Different MethodDefs share a token.");
        var left = new Subject<string>();
        var right = new Subject<object>();
        string? seen = null;
        left.Changed += item => seen = item;
        left.Set("token");
        right.Set(right);
        Parent call = left;
        if (seen != left.Field || !ReferenceEquals(right.Field, right) || left.Count != 1 || right.Count != 1
            || call.Echo(13) != 13 || (int)first.Invoke(left, [17])! != 17 || (int)second.Invoke(right, [19])! != 19)
            throw new Exception("Reflection or virtual dispatch failed.");
        Console.WriteLine("definition tokens passed");
    }
}
