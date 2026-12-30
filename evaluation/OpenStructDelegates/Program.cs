using System.Reflection;
using System.Runtime.CompilerServices;

delegate int Mutate<T>(ref T receiver, int amount);
delegate int ByValue<T>(T receiver, int amount);
delegate int Alias<T>(ref T receiver, ref int target);
delegate object Read<T>(ref T receiver);
delegate void Fail<T>(ref T receiver);

struct Counter<T>
{
    public int Value;
    public T Data;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Add(int amount) => Value += amount;
    public int Subtract(int amount) => Value -= amount;
    public object Get() => Data!;
    public object Other() => Data!;
    public int Share(ref int arg)
    {
        Value += 7;
        arg *= 2;
        return Value;
    }
    public void Throw()
    {
        Value++;
        throw new InvalidOperationException("inside");
    }
}

static class Program
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        var counter = new Counter<string> { Value = 3, Data = "item" };
        var type = typeof(Counter<string>);
        var info = type.GetMethod("Add")!;
        var add = info.CreateDelegate<Mutate<Counter<string>>>();
        var again = (Mutate<Counter<string>>)Delegate.CreateDelegate(typeof(Mutate<Counter<string>>), info);
        var sub = type.GetMethod("Subtract")!.CreateDelegate<Mutate<Counter<string>>>();
        Check(add.Target == null && add.Method == info, "open method identity");
        Check(add == again && add != sub, "open delegate equality");
        Check(add(ref counter, 1) == 4 && counter.Value == 4, "write through receiver");
        Check(sub(ref counter, 1) == 3 && counter.Value == 3, "second method");
        var alias = type.GetMethod("Share")!.CreateDelegate<Alias<Counter<string>>>();
        Check(alias(ref counter, ref counter.Value) == 20 && counter.Value == 20, "byref alias");
        var fail = type.GetMethod("Throw")!.CreateDelegate<Fail<Counter<string>>>();
        try { fail(ref counter); throw new Exception("exception missing"); }
        catch (InvalidOperationException ex) { Check(ex.Message == "inside" && counter.Value == 21, "write before throw"); }
        var read = type.GetMethod("Get")!.CreateDelegate<Read<Counter<string>>>();
        var other = type.GetMethod("Other")!.CreateDelegate<Read<Counter<string>>>();
        Check(read != other && (string)read(ref counter) == "item", "reference result");
        var numbers = new Counter<int> { Value = 11, Data = 9 };
        var get = typeof(Counter<int>).GetMethod("Get")!.CreateDelegate<Read<Counter<int>>>();
        Check((int)get(ref numbers) == 9, "value generic owner");
        Check(Delegate.CreateDelegate(typeof(ByValue<Counter<string>>), info, false) == null, "reject by-value self");
        TryWrong(info);
        object boxed = counter;
        var closed = info.CreateDelegate<Func<int, int>>(boxed);
        Check(closed(3) == 24 && ((Counter<string>)boxed).Value == 24 && counter.Value == 21, "closed boxed receiver");
        Check((int)info.Invoke(boxed, [2])! == 26 && ((Counter<string>)boxed).Value == 26, "ordinary reflection");
        return 100;
    }

    static void TryWrong(MethodInfo info)
    {
        try
        {
            info.CreateDelegate<Mutate<Counter<object>>>();
            throw new Exception("wrong receiver accepted");
        }
        catch (ArgumentException) { Console.WriteLine("PASS reject other constructed receiver"); }
    }
}
