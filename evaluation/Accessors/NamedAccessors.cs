using System.Runtime.CompilerServices;

internal abstract class AccessBase
{
    public virtual AccessBase Pick(AccessBase other) => other;
}

internal sealed class AccessItem : AccessBase
{
    public int Value { get; }
    public override AccessBase Pick(AccessBase other) => this;
    private AccessItem(int value) => Value = value;
}

internal sealed class AccessStore
{
    private readonly AccessBase item;
    private AccessStore(AccessBase value) => item = value;
    private AccessStore(object value) => throw new Exception("wrong constructor");
    private AccessItem Select(AccessBase value, bool useOld) => (AccessItem)(useOld ? item : value);
    private AccessItem Select(object value, bool useOld) => throw new Exception("wrong argument");
    private Task<AccessItem> Read() => Task.FromResult((AccessItem)item);
}

internal static class NamedAccessors
{
    private const string Item = "AccessItem, Accessors";
    private const string Base = "AccessBase, Accessors";
    private const string Store = "AccessStore, Accessors";

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType(Item)]
    private static extern object Make(int n);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType(Store)]
    private static extern object Save([UnsafeAccessorType(Base)] object value);

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    [return: UnsafeAccessorType(Item)]
    private static extern object Select([UnsafeAccessorType(Store)] object store,
                                        [UnsafeAccessorType(Base)] object item, bool useOld);

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    [return: UnsafeAccessorType("System.Threading.Tasks.Task`1[[AccessItem, Accessors]], System.Runtime")]
    private static extern object Read([UnsafeAccessorType(Store)] object store);

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    [return: UnsafeAccessorType(Base)]
    private static extern object Pick([UnsafeAccessorType(Base)] object target, [UnsafeAccessorType(Base)] object next);

    public static void Run()
    {
        object first = Make(1), next = Make(2), store = Save(first);
        if (!ReferenceEquals(Pick(first, next), first)
            || !ReferenceEquals(Select(store, next, true), first) || !ReferenceEquals(Select(store, next, false), next)
            || ((Task<AccessItem>)Read(store)).Result.Value != 1)
            throw new Exception("named accessor mismatch");

        // Conversion must happen even when the selected member ignores the argument.
        try { Select(store, new object(), true); throw new Exception("missing parameter cast"); }
        catch (InvalidCastException) { }
        try { Select(first, next, false); throw new Exception("missing receiver cast"); }
        catch (InvalidCastException) { }
        try { Save(new object()); throw new Exception("missing constructor cast"); }
        catch (InvalidCastException) { }
        try { Select(null!, new object(), true); throw new Exception("missing argument cast before callvirt"); }
        catch (InvalidCastException) { }
        try { Select(null!, next, false); throw new Exception("missing null check"); }
        catch (NullReferenceException) { }
        Console.WriteLine("Named accessors OK");
    }
}
