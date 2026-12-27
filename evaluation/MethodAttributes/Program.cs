using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
abstract class GroupAttribute : Attribute { }

sealed class SelectedAttribute : GroupAttribute
{
    public readonly int Code;
    public int Extra { get; set; }
    public SelectedAttribute(int code) { Code = code; }
    public SelectedAttribute(string unused) { throw new Exception("unselected constructor"); }
}

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
sealed class LocalAttribute : Attribute { }
sealed class DeclaredAttribute : Attribute { }
sealed class HiddenAttribute : Attribute { }
sealed class DataAttribute : Attribute { }
sealed class OtherAttribute : Attribute { }
sealed class DynamicAttribute : Attribute { }

class Parent
{
    [Selected(17, Extra = 5), Local, Declared, Other]
    public virtual void Run() { }
    [Hidden]
    public virtual void Hide() { }
    [Selected("different method")]
    public virtual void Unused() { }
}

sealed class Child : Parent
{
    public override void Run() { }
    public new void Hide() { }
    [Data]
    public void Describe() { }
}

sealed class Box<T>
{
    [Selected(31, Extra = 8)]
    public void Run() { }
}

sealed class Unknown
{
    [Dynamic]
    public void Run() { }
}

static class Program
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
    private const DynamicallyAccessedMemberTypes Methods = DynamicallyAccessedMemberTypes.PublicMethods;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read([DynamicallyAccessedMembers(Methods)] Type owner)
    {
        var method = owner.GetMethod("Run", Flags)!;
        var selected = (SelectedAttribute)method.GetCustomAttributes(typeof(GroupAttribute), true)[0];
        return selected.Code + selected.Extra;
    }

    static int Relay(Type owner, int depth) => depth == 0 ? Read(owner) : Again(owner, depth - 1);
    static int Again(Type owner, int depth) => Relay(owner, depth);
    static int Closed<T>() => Relay(typeof(Box<T>), 1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Inspect([DynamicallyAccessedMembers(Methods)] Type owner)
    {
        var method = owner.GetMethod("Run", Flags)!;
        Console.WriteLine(method.GetCustomAttributes(typeof(LocalAttribute), true).Length);
        Console.WriteLine(method.GetCustomAttributes(typeof(DeclaredAttribute), false).Length);
        Console.WriteLine(owner.GetMethod("Hide", Flags)!.GetCustomAttributes(typeof(HiddenAttribute), true).Length);
        var metadata = owner.GetMethod("Describe", Flags)!;
        Console.WriteLine(metadata.IsDefined(typeof(DataAttribute), false));
        Console.WriteLine(metadata.GetCustomAttributesData().Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type RuntimeOwner() => typeof(Unknown);

    static int Unresolved([DynamicallyAccessedMembers(Methods)] Type owner)
        => owner.GetMethod("Run", Flags)!.GetCustomAttributes(typeof(DynamicAttribute), true).Length;

    static void Main(string[] args)
    {
        Console.WriteLine(Relay(typeof(Child), 2));
        Console.WriteLine(Closed<string>());
        Console.WriteLine(Closed<int>());
        Inspect(typeof(Child));
        if (args.Length != 0) Console.WriteLine(Unresolved(RuntimeOwner()));
    }
}
