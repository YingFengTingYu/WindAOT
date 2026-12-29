using System.Reflection;
using System.Runtime.CompilerServices;

sealed class AccessorBox
{
    public int Written;
    public int GetPath { get => 7; set => throw new Exception("unused setter"); }
    public int SetPath { get => throw new Exception("unused getter"); set => Written = value; }
    public int ForwardPath => 17;
    public int PublicPath => 19;
    public int HiddenPath { private get => 23; set => throw new Exception("unused setter"); }
    public int InvisiblePath { private get => throw new Exception("hidden"); set => throw new Exception("unused setter"); }
    public int NamedPath => throw new Exception("metadata only");
    public int FromMethod() => 29;
    public int FromInitializer() => 31;
    public int NeverCalled() => throw new Exception("unrelated");
}

sealed class MethodCache
{
    readonly MethodInfo stored;
    readonly MethodInfo initialized = typeof(AccessorBox).GetMethod(nameof(AccessorBox.FromInitializer))!;

    public MethodCache(MethodInfo method) => stored = method;
    public int Read(AccessorBox box) => (int)stored.Invoke(box, null)!;
    public int Current(AccessorBox box) => (int)initialized.Invoke(box, null)!;
}

static class ForwardedAccessors
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Func<object, object?>? CreateGetter(PropertyInfo property)
    {
        var getter = property.GetMethod;
        return getter is null ? null : obj => getter.Invoke(obj, null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Action<object, object?>? CreateSetter(PropertyInfo property)
    {
        var setter = property.SetMethod;
        return setter is null ? null : (obj, value) => setter.Invoke(obj, new[] { value });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Call(MethodInfo method, AccessorBox box) => (int)method.Invoke(box, null)!;
    static int Forward(PropertyInfo property, AccessorBox box) => Call(property.GetMethod!, box);
    static int? PublicOnly(PropertyInfo property, AccessorBox box) => (int?)property.GetGetMethod()?.Invoke(box, null);
    static int Hidden(PropertyInfo property, AccessorBox box) => (int)property.GetGetMethod(true)!.Invoke(box, null)!;
    static string Describe(PropertyInfo property) => property.GetMethod!.Name;

    public static void Run()
    {
        var box = new AccessorBox();
        var getter = CreateGetter(typeof(AccessorBox).GetProperty(nameof(AccessorBox.GetPath))!)!;
        var setter = CreateSetter(typeof(AccessorBox).GetProperty(nameof(AccessorBox.SetPath))!)!;
        var cache = new MethodCache(typeof(AccessorBox).GetMethod(nameof(AccessorBox.FromMethod))!);
        setter(box, 13);
        if ((int)getter(box)! != 7 || box.Written != 13
            || Forward(typeof(AccessorBox).GetProperty(nameof(AccessorBox.ForwardPath))!, box) != 17
            || PublicOnly(typeof(AccessorBox).GetProperty(nameof(AccessorBox.PublicPath))!, box) != 19
            || PublicOnly(typeof(AccessorBox).GetProperty(nameof(AccessorBox.InvisiblePath))!, box) is not null
            || Hidden(typeof(AccessorBox).GetProperty(nameof(AccessorBox.HiddenPath))!, box) != 23
            || Describe(typeof(AccessorBox).GetProperty(nameof(AccessorBox.NamedPath))!) != "get_NamedPath"
            || cache.Read(box) != 29 || cache.Current(box) != 31)
            throw new Exception("Incorrect forwarded accessor");
        Console.WriteLine("Forwarded accessors OK");
    }
}
