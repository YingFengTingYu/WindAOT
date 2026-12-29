using System.Reflection;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
sealed class MarkAttribute : Attribute { }

class Earlier
{
    public virtual int Read(int value) => value;
}

class Scope : Earlier
{
    [Mark] public new virtual int Read(int value) => value;
    public virtual string Read(string value) => value;
    public virtual T Echo<T>(T value) => value;
    public virtual T Echo<T>(T first, T second) => second;
}

class Middle : Scope
{
    public override int Read(int value) => value;
    public override T Echo<T>(T value) => value;
}

sealed class Last : Middle
{
    public override int Read(int value) => value;
    public override T Echo<T>(T value) => value;
}

static class Program
{
    static void Main()
    {
        // Neither allocate a receiver nor ask for all public methods of
        // a base. Only a selected override requires the ancestor rows.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var read = typeof(Last).GetMethod(nameof(Last.Read), flags)!;
        var echo = typeof(Last).GetMethod(nameof(Last.Echo), flags)!;
        var root = read.GetBaseDefinition();
        var generic = echo.GetBaseDefinition();
        Console.WriteLine(root.DeclaringType!.Name);
        Console.WriteLine(root.ReflectedType!.Name);
        Console.WriteLine(generic.DeclaringType!.Name);
        Console.WriteLine(generic.IsGenericMethodDefinition);
        Console.WriteLine(generic.ReturnType == generic.GetGenericArguments()[0]);
        Console.WriteLine(read.IsDefined(typeof(MarkAttribute), true));
        Console.WriteLine(read.IsDefined(typeof(MarkAttribute), false));
    }
}
