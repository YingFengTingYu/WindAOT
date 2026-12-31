using System;

ref struct Cursor<T>
{
    public int Index;
    public T Value;

    public T Next()
    {
        Index++;
        return Value;
    }
}

delegate T Advance<T>(ref Cursor<T> cursor);
delegate string Copy(Cursor<string> cursor);
delegate string Other(ref Cursor<object> cursor);

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        var text = new Cursor<string> { Value = "item" };
        var method = typeof(Cursor<string>).GetMethod("Next")!;
        var next = method.CreateDelegate<Advance<string>>();
        Check(next(ref text) == "item" && text.Index == 1, "write through stack receiver");
        Check(Delegate.CreateDelegate(typeof(Copy), method, false) == null, "reject by-value receiver");
        Check(Delegate.CreateDelegate(typeof(Other), method, false) == null, "reject other closed receiver");

        var number = new Cursor<int> { Value = 73 };
        var read = (Advance<int>)typeof(Cursor<int>).GetMethod("Next")!.CreateDelegate(typeof(Advance<int>));
        Check(read(ref number) == 73 && number.Index == 1, "value type argument");
        return 100;
    }
}
