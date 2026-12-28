using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

static class Counters
{
    public static int Seen;
}

sealed class InspectAttribute : Attribute
{
    public InspectAttribute(int code) => Counters.Seen += code;
    public InspectAttribute(string unused) => throw new Exception("unused constructor");
    public int Extra { get => 0; set => Counters.Seen += value; }
}

sealed class UnrelatedAttribute : Attribute
{
    public UnrelatedAttribute() => throw new Exception("not a descriptor property");
}

abstract class Validated
{
    readonly ValidationContext context;

    // The validation store discovers the concrete type through the context.
    // Its first cache fill reads the descriptors of every public property.
    protected Validated() => context = new ValidationContext(this);

    [Inspect(5)]
    public int Inherited => 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Check(string value)
    {
        context.MemberName = "Name";
        return Validator.TryValidateProperty(value, context, null);
    }
}

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
sealed class Item : Validated
{
    [Inspect(10, Extra = 2), Required]
    public string Name { get; set; } = "";

    [Unrelated]
    public static int Static => 0;
    [Unrelated]
    public int this[int index] => index;
    [Unrelated]
    private int Private => 1;
    [Unrelated]
    public int WriteOnly { set { } }
    [Unrelated]
    public int HiddenGetter { private get; set; }
}

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
sealed class MetadataOnly
{
    [Inspect("metadata only")]
    public int Value => 7;
}

sealed class Other
{
    [Unrelated]
    public int Value => 11;
}

static class Program
{
    static int Main()
    {
        var data = typeof(MetadataOnly).GetProperty(nameof(MetadataOnly.Value))!.GetCustomAttributesData();
        if (data.Count != 1 || new Other().Value != 11) return 2;
        var item = new Item();
        bool empty = item.Check("");
        bool valid = item.Check("ok");
        Console.WriteLine(empty);
        Console.WriteLine(valid);
        Console.WriteLine(Counters.Seen);
        return !empty && valid && Counters.Seen == 17 ? 0 : 1;
    }
}
