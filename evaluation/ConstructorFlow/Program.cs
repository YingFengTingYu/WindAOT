using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Reflection;
using D = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

static class Program
{
    private const D Public = D.PublicConstructors;

    delegate string Inspect([DynamicallyAccessedMembers(Public)] Type type);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Item Construct([DynamicallyAccessedMembers(Public)] Type type, int n)
    {
        var constructors = type.GetConstructors();
        if (constructors.Length != 1)
            throw new Exception(type.Name + " public constructor count " + constructors.Length);
        return (Item)constructors[0].Invoke([n]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Item Forward([DynamicallyAccessedMembers(Public)] Type input, int n)
        => Construct(input, n);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Item Generic<[DynamicallyAccessedMembers(Public)] T>(int n)
        => Forward(typeof(T), n);

    [MethodImpl(MethodImplOptions.NoInlining)]
    [return: DynamicallyAccessedMembers(Public)]
    static Type Relay([DynamicallyAccessedMembers(Public)] Type t) => t;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Item ByInfo([DynamicallyAccessedMembers(Public)] TypeInfo input, int n)
        => Forward(input, n);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Item ByInterface([DynamicallyAccessedMembers(Public)] IReflect input, int n)
        => Forward((Type)input, n);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ByOutput([DynamicallyAccessedMembers(Public)] out Type input)
        => input = typeof(Output);

    [DynamicallyAccessedMembers(Public)]
    static TypeInfo? InformationField;

    [DynamicallyAccessedMembers(Public)]
    static IReflect? InterfaceProperty { get; set; }

    [return: DynamicallyAccessedMembers(Public)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static TypeInfo ReturnInfo() => typeof(Returned).GetTypeInfo();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string KeepDefault([DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] Type type) => type.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Stay([DynamicallyAccessedMembers(Public)] ref Type value, int tag)
    {
        if (tag < 0) throw new ArgumentOutOfRangeException(nameof(tag));
    }

    sealed class Box<[DynamicallyAccessedMembers(Public)] T>
    {
        public static Item New(int n) => Construct(typeof(T), n);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Label(Type type) => type.Name;

    static void Check(Item item, int expected)
    {
        if (item.Read() != expected) throw new Exception("incorrect invocation");
        Console.WriteLine(item.GetType().Name + "=" + expected);
    }

    static void Main()
    {
        Check(Forward(typeof(Direct), 1), 11);
        Check(Generic<Closed>(2), 22);
        Check(Box<Owner>.New(3), 33);
        Check(Forward(Relay(typeof(Relayed)), 4), 44);
        Inspect callback = Label;
        Console.WriteLine(callback(typeof(Invoked)));
        Func<int, Item> genericCallback = Generic<GenericDelegate>;
        Check(genericCallback(6), 66);
        Check(ByInfo(typeof(Information).GetTypeInfo(), 8), 88);
        Check(ByInterface(typeof(Contract), 9), 99);
        Type output = typeof(Cold);
        ByOutput(out output);
        Check(Forward(output, 10), 110);
        InformationField = typeof(FieldOwner).GetTypeInfo();
        Check(Construct(InformationField, 11), 121);
        InterfaceProperty = typeof(PropertyOwner);
        Check(Construct((Type)InterfaceProperty, 12), 132);
        Check(Construct(ReturnInfo(), 13), 143);
        Console.WriteLine(KeepDefault(typeof(OnlyDefault)));
        Type reference = typeof(RefOwner);
        Stay(ref reference, 1);
        Check(Construct(reference, 14), 154);
        Console.WriteLine(Label(typeof(Cold)));
    }
}

abstract class Item(int value)
{
    public virtual int Read() => value;
}

sealed class Direct(int value) : Item(value + 10);
sealed class Closed(int value) : Item(value + 20);
sealed class Owner(int value) : Item(value + 30);
sealed class Relayed(int value) : Item(value + 40);
sealed class Invoked(int value) : Item(value + 50);
sealed class GenericDelegate(int value) : Item(value + 60);
sealed class Information(int value) : Item(value + 80);
sealed class Contract(int value) : Item(value + 90);
sealed class Output(int value) : Item(value + 100);
sealed class FieldOwner(int value) : Item(value + 110);
sealed class PropertyOwner(int value) : Item(value + 120);
sealed class Returned(int value) : Item(value + 130);
sealed class RefOwner(int value) : Item(value + 140);
sealed class OnlyDefault
{
    public OnlyDefault() { }
    public OnlyDefault(int x) => throw new Exception("unrequested");
}
sealed class Cold : Item
{
    public Cold(int n) : base(n) => throw new Exception("cold constructor reached");
}
