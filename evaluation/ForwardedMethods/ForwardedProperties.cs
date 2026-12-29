using System.Reflection;
using System.Runtime.CompilerServices;

sealed class PropertyBox
{
    public int Written;
    public int ReadOnlyPath { get => 11; set => throw new Exception("unused setter"); }
    public int WriteOnlyPath { get => throw new Exception("unused getter"); set => Written = value; }
    public int CachedValue => 23;
    public int InitializedValue => 37;
    public int CapturedValue => 41;
    public int OnlyNamed => throw new Exception("metadata only");
    public int Unrelated => throw new Exception("unrelated");
}

sealed class PropertyCache
{
    readonly PropertyInfo stored;
    readonly PropertyInfo initialized = typeof(PropertyBox).GetProperty(nameof(PropertyBox.InitializedValue))!;

    public PropertyCache(PropertyInfo property) => stored = property;
    public int Read(PropertyBox box) => (int)stored.GetValue(box)!;
    public int Current(PropertyBox box) => (int)initialized.GetValue(box)!;
}

static class ForwardedProperties
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(PropertyInfo property, PropertyBox box, bool repeat) =>
        repeat ? Read(property, box, false) : (int)property.GetValue(box)!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Set(PropertyInfo property, PropertyBox box, int value) => property.SetValue(box, value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Func<PropertyBox, int> Capture(PropertyInfo property) => box => (int)property.GetValue(box)!;

    static string Describe(PropertyInfo property) => property.Name;

    public static void Run()
    {
        var box = new PropertyBox();
        Set(typeof(PropertyBox).GetProperty(nameof(PropertyBox.WriteOnlyPath))!, box, 17);
        var cache = new PropertyCache(typeof(PropertyBox).GetProperty(nameof(PropertyBox.CachedValue))!);
        var captured = Capture(typeof(PropertyBox).GetProperty(nameof(PropertyBox.CapturedValue))!);
        if (Read(typeof(PropertyBox).GetProperty(nameof(PropertyBox.ReadOnlyPath))!, box, true) != 11
            || box.Written != 17 || cache.Read(box) != 23 || cache.Current(box) != 37 || captured(box) != 41
            || Describe(typeof(PropertyBox).GetProperty(nameof(PropertyBox.OnlyNamed))!) != nameof(PropertyBox.OnlyNamed))
            throw new Exception("Incorrect forwarded property");
        Console.WriteLine("Property accessors OK");
    }
}
