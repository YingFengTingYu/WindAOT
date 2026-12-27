using System.Reflection;
using System.Runtime.CompilerServices;

// A metadata read may decode a blob and instantiate the CoreLib description
// structs. It must not run this constructor or the named property setters.
enum Flag : ushort { Small = 7, Large = 500 }
enum Role : sbyte { Negative = -3, Other = 1 }

class ParentAttribute : Attribute
{
    public string? BaseField;
    public Type? BaseType { get => null; set => Fail(); }
    protected static void Fail() => throw new Exception("Metadata executed an attribute setter");
}

sealed class DataAttribute : ParentAttribute
{
    public int Number;
    public Flag Level;
    public object? Box { get => null; set => Fail(); }
    public Role[]? Items { get => null; set => Fail(); }
    public string? Nothing { get => null; set => Fail(); }
    public DataAttribute(byte value) => throw new Exception("Metadata executed an attribute constructor");
}

[Data(21, Items = new[] { Role.Negative, Role.Other }, BaseType = typeof(string),
      Level = Flag.Large, Nothing = null, BaseField = "inherited", Box = Role.Negative, Number = 71)]
class Mixed { }

[Data(17)]
class Empty { }

sealed class OverrideData : CustomAttributeData
{
    public override IList<CustomAttributeNamedArgument> NamedArguments => Array.Empty<CustomAttributeNamedArgument>();
    public bool EmptyBase() => base.NamedArguments is null;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static CustomAttributeData Data(Type type)
    {
        foreach (var item in type.GetCustomAttributesData())
            if (item.AttributeType == typeof(DataAttribute))
                return item;
        throw new Exception("Missing data");
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Main()
    {
        var data = Data(typeof(Mixed));
        var args = data.NamedArguments;
        Check(args.Count == 7 && args.IsReadOnly && ReferenceEquals(args, data.NamedArguments), "Named list");
        Check((byte)data.ConstructorArguments[0].Value! == 21, "Constructor after named");
        Check(ReferenceEquals(args, data.NamedArguments), "Lost named list");
        try { args.Clear(); throw new Exception("Mutable list"); } catch (NotSupportedException) { }
        foreach (var arg in args)
        {
            var member = arg.MemberInfo;
            var typed = arg.TypedValue;
            Check(member.Name == arg.MemberName && member.ReflectedType == typeof(DataAttribute), "Reflected owner");
            Check(member.DeclaringType == (arg.MemberName.StartsWith("Base") ?
                typeof(ParentAttribute) : typeof(DataAttribute)), "Declaring owner");
            Check(arg.IsField == (member is FieldInfo), "Field flag");
            Console.WriteLine(arg.MemberName);
            switch (arg.MemberName)
            {
                case "BaseField":
                    Check(typed.ArgumentType == typeof(string) && (string)typed.Value! == "inherited", "BaseField");
                    break;
                case "Number":
                    Check(typed.ArgumentType == typeof(int) && (int)typed.Value! == 71, "Number");
                    break;
                case "Level":
                    Check(typed.ArgumentType == typeof(Flag) && (ushort)typed.Value! == 500, "Level");
                    break;
                case "BaseType":
                    Check(typed.ArgumentType == typeof(Type) && (Type)typed.Value! == typeof(string), "BaseType");
                    break;
                case "Box":
                    Check(typed.ArgumentType == typeof(Role) && (sbyte)typed.Value! == -3, "Object slot");
                    break;
                case "Nothing":
                    Check(typed.ArgumentType == typeof(string) && typed.Value is null, "Null");
                    break;
                case "Items":
                    var values = (IList<CustomAttributeTypedArgument>)typed.Value!;
                    Check(typed.ArgumentType == typeof(Role[]) && values.IsReadOnly && values.Count == 2 &&
                        values[0].ArgumentType == typeof(Role) && (sbyte)values[0].Value! == -3 &&
                        values[1].ArgumentType == typeof(Role) && (sbyte)values[1].Value! == 1, "Array");
                    break;
                default: throw new Exception("Unknown member");
            }
        }
        var second = Data(typeof(Empty));
        var fixedArgs = second.ConstructorArguments;
        Check((byte)fixedArgs[0].Value! == 17 && second.NamedArguments.Count == 0 &&
              second.NamedArguments.IsReadOnly && ReferenceEquals(fixedArgs, second.ConstructorArguments), "Empty named list");
        var getter = typeof(CustomAttributeData).GetProperty(nameof(CustomAttributeData.NamedArguments))!.GetMethod!;
        Check(ReferenceEquals(getter.Invoke(data, null), args), "Virtual invoke");
        var bound = (Func<IList<CustomAttributeNamedArgument>>)getter.CreateDelegate(
            typeof(Func<IList<CustomAttributeNamedArgument>>), data);
        Check(ReferenceEquals(bound(), args), "Bound getter");
        CustomAttributeData custom = new OverrideData();
        Check(((OverrideData)custom).EmptyBase() && custom.NamedArguments.Count == 0, "Managed override");
        Check(((IList<CustomAttributeNamedArgument>)getter.Invoke(custom, null)!).Count == 0, "Override via Invoke");
        Console.WriteLine("descriptions ok");
    }
}
