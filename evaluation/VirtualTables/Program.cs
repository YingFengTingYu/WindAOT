using System.Reflection;
using System.Runtime.CompilerServices;

// Equal slot functions and identical stripped implementations can reuse one
// dispatch table. Two different stripped implementations can have identical
// traps. Reflection must still report the selected declaring type.
class Parent
{
    public int Offset;
    public virtual int Read(int x) => x + Offset;
    public virtual int Unused(int x) => x + 17;
}
sealed class First : Parent { }
sealed class Second : Parent { }
sealed class Third : Parent { public override int Unused(int x) => x + 19; }
sealed class Fourth : Parent { public override int Unused(int x) => x + 23; }
sealed class Changed : Parent { public override int Read(int x) => x + Offset + 13; }

static class Program
{
    static void Main()
    {
        var a = new First { Offset = 1 };
        var b = new Second { Offset = 2 };
        var c = new Third { Offset = 3 };
        var d = new Fourth { Offset = 4 };
        var changed = new Changed { Offset = 5 };
        Check(a, typeof(First), typeof(Parent));
        Check(b, typeof(Second), typeof(Parent));
        Check(c, typeof(Third), typeof(Parent));
        Check(d, typeof(Fourth), typeof(Parent));
        Check(changed, typeof(Changed), typeof(Changed));
        Console.WriteLine(a.GetType() != b.GetType());
        Console.WriteLine(((Func<int, int>)a.Read) != ((Func<int, int>)b.Read));
        Console.WriteLine(((Func<int, int>)a.Read).Method.MetadataToken == ((Func<int, int>)b.Read).Method.MetadataToken);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(Parent value, Type owner, Type methodOwner)
    {
        Func<int, int> read = value.Read;
        GC.Collect();
        Console.WriteLine(value.GetType() == owner);
        Console.WriteLine(read.Method.DeclaringType == methodOwner);
        Console.WriteLine(value.Read(5));
        Console.WriteLine(read(7));
        Console.WriteLine(typeof(Parent).GetMethod(nameof(Parent.Read))!.Invoke(value, [11]));
    }
}
