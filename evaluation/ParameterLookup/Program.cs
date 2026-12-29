using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

// The reflected method is known. Its ParameterInfo objects cross a field
// before the individual attribute reads, as in a cached call-site binder.
var method = typeof(Endpoint).GetMethod(nameof(Endpoint.Handle))!;
return new Reader(method.GetParameters()).Check();

sealed class Reader(ParameterInfo[] parameters)
{
    public int Check()
    {
        var empty = parameters[0];
        bool clean = empty.GetCustomAttribute<TextKeyAttribute>(false) is null
            && empty.GetCustomAttribute<BoxedKeyAttribute>(false) is null
            && empty.GetCustomAttribute<FromKeyedServicesAttribute>(false) is null;
        Console.WriteLine(clean);
        var key = parameters[3].GetCustomAttribute<FromKeyedServicesAttribute>(false)?.Key as string;
        Console.WriteLine(key ?? "absent");
        var text = parameters[1].GetCustomAttribute<TextKeyAttribute>(false)?.Key;
        Console.WriteLine(text ?? "absent");
        var boxed = parameters[2].GetCustomAttribute<BoxedKeyAttribute>(false)?.Key as string;
        Console.WriteLine(boxed ?? "absent");
        return clean && text == "text" && boxed == "boxed" && key == "request" ? 0 : 1;
    }
}

public sealed class TextKeyAttribute(string key) : Attribute { public string Key => key; }
public class BoxedKeyAttribute(object key) : Attribute { public object Key => key; }
public sealed class HiddenKeyAttribute() : BoxedKeyAttribute("unused");
public sealed class ReturnKeyAttribute() : BoxedKeyAttribute("return");
public sealed class UnrelatedAttribute : Attribute;

public sealed class Endpoint : Handler;
public abstract class Handler
{
    [return: ReturnKey]
    public int Handle(int empty, [TextKey("text"), Unrelated] int first, [BoxedKey("boxed")] object second,
        [FromKeyedServices("request")] int third) => 0;

    public void Other([HiddenKey] int value) { }
}
