using System.Diagnostics.CodeAnalysis;
using System.Reflection;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
sealed class MarkerAttribute : Attribute { }

class Root<T>
{
    public virtual int First(int value) => value;
    [Marker] public virtual T Select(T value) => value;
    public virtual T Echo<U>(U unused, T value) => value;
}

class Leaf<T> : Root<T>
{
    public override T Select(T value) => value;
    public override T Echo<U>(U unused, T value) => value;
}

class Middle { public int Read() => 1; }
class Display : Middle
{
    public override string ToString() => "display";
    public override int GetHashCode() => 31;
}

class Hidden { public new virtual string ToString() => "hidden"; }
class Last : Hidden { public override string ToString() => "last"; }

static class Program
{
    static void Check([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        Type owner, string name, bool marked = false)
    {
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.DeclaredOnly | BindingFlags.Instance)!;
        var root = method.GetBaseDefinition();
        bool inherited = method.IsDefined(typeof(MarkerAttribute), true);
        Console.WriteLine(root.Name);
        Console.WriteLine(root.IsGenericMethodDefinition);
        Console.WriteLine(inherited);
        if (root.DeclaringType != owner || root.ReflectedType != owner || inherited != marked ||
            method.IsDefined(typeof(MarkerAttribute), false))
            throw new Exception("Incorrect virtual method or inherited attribute.");
    }

    static void Main()
    {
        var instance = new Leaf<int>();
        Console.WriteLine(instance.Select(27));
        Console.WriteLine(instance.Echo("unused", 28));
        Console.WriteLine(new Display().ToString());
        Console.WriteLine(new Last().ToString());
        Check(typeof(Display), typeof(object), "ToString");
        Check(typeof(Display), typeof(object), "GetHashCode");
        Check(typeof(Last), typeof(Hidden), "ToString");
        Check(typeof(Leaf<>), typeof(Leaf<>).BaseType!, "Select", true);
        Check(typeof(Leaf<>), typeof(Leaf<>).BaseType!, "Echo");
        Check(typeof(Leaf<int>), typeof(Root<int>), "Select", true);
        Check(typeof(Leaf<int>), typeof(Root<int>), "Echo");
    }
}
