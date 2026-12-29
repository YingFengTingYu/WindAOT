using System.Reflection;
using ParameterSource;

if (args is ["--counts"] or ["--fault"])
{
    Counts.Throw = args[0] == "--fault";
    var parameter = typeof(Child).GetMethod(nameof(Child.Run))!.GetParameters()[0];
    new Presence(parameter).Report();
    return;
}

var method = typeof(Leaf).GetMethod(nameof(Leaf.Execute))!;
var argsInfo = method.GetParameters();
var reader = new Reader(argsInfo);
Console.WriteLine(reader.Read(0, false) ?? "-");
Console.WriteLine(reader.Read(0, true) ?? "-");
Console.WriteLine(reader.Read(1, true) ?? "-");
Console.WriteLine(reader.Read(2, true) ?? "-");
Console.WriteLine(reader.Read(3, true) ?? "-");
Console.WriteLine(reader.Read(3, false) ?? "-");
Console.WriteLine(reader.Local(0) ?? "-");
Console.WriteLine(reader.Local(3) ?? "-");
Console.WriteLine(argsInfo[0].ParameterType == typeof(string));
Console.WriteLine(argsInfo[1].GetCustomAttribute<KeyAttribute>()?.Name ?? "-");
Console.WriteLine(Attribute.IsDefined(argsInfo[1], typeof(KeyAttribute), true));
Console.WriteLine(argsInfo[1].IsDefined(typeof(KeyAttribute), true));
Console.WriteLine(argsInfo[1].GetCustomAttributes(typeof(KeyAttribute), true).Length);
Console.WriteLine(method.ReturnParameter.GetCustomAttribute<ResultAttribute>(true)?.Name ?? "-");
Console.WriteLine(typeof(NewSlot).GetMethod(nameof(NewSlot.Execute))!.GetParameters()[0]
    .GetCustomAttribute<KeyAttribute>(true)?.Name ?? "-");

sealed class Reader(ParameterInfo[] parameters)
{
    public string? Read(int index, bool inherit) =>
        parameters[index].GetCustomAttribute<KeyAttribute>(inherit)?.Name;
    public string? Local(int index) =>
        parameters[index].GetCustomAttribute<LocalAttribute>(true)?.Name;
}

[AttributeUsage(AttributeTargets.Parameter, Inherited = true)]
public sealed class KeyAttribute(string name) : Attribute { public string Name => name; }

[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class LocalAttribute(string name) : Attribute { public string Name => name; }

[AttributeUsage(AttributeTargets.ReturnValue, Inherited = true)]
public sealed class ResultAttribute(string name) : Attribute { public string Name => name; }

public class Parent<T>
{
    [return: Result("result")]
    public virtual int Execute([Key("root"), Local("private")] T first, [Key("base")] T second,
        int empty, [Key("hidden")] int fourth) => 0;
}

public class Middle<T> : Parent<T>
{
    public override int Execute([Key("middle")] T first, T second, int empty, int fourth) => 1;
}

public sealed class Leaf : Middle<string>
{
    public override int Execute(string first, string second, int empty,
        [Key("leaf"), Local("local")] int fourth) => 2;
}

public class NewSlot : Parent<string>
{
    public new virtual int Execute(string first, string second, int empty, int fourth) => 3;
}

public sealed class Child : Base<int>
{
    public override void Run([Shadow("child")] int value) { }
}

sealed class Presence(ParameterInfo parameter)
{
    public void Report()
    {
        Console.WriteLine(parameter.GetCustomAttribute<GroupAttribute>(true)?.Key ?? "-");
        Console.WriteLine(parameter.GetCustomAttribute<ShadowAttribute>(true)?.Key ?? "-");
        Console.WriteLine(parameter.IsDefined(typeof(MetadataOnlyAttribute), true));
        try { Console.WriteLine(Attribute.IsDefined(parameter, typeof(MetadataOnlyAttribute), true)); }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        Console.WriteLine(Counts.Local);
        Console.WriteLine(Counts.Hidden);
        Console.WriteLine(Counts.Metadata);
    }
}
