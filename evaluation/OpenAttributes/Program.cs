using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
class NoteAttribute<T>(int id) : Attribute
{
    public readonly int Id = id;
    public int Extra { get; set; }
}

sealed class DerivedAttribute : NoteAttribute<string>
{
    public DerivedAttribute() : base(13) { }
}

sealed class MetadataOnlyAttribute<T> : Attribute
{
    public MetadataOnlyAttribute() => throw new Exception("IsDefined must not invoke a factory");
}

sealed class UnrelatedAttribute : Attribute
{
    public UnrelatedAttribute() => throw new Exception("Unrelated attribute");
}

[Note<int>(7, Extra = 3), Unrelated, MetadataOnly<int>]
class First { }
[Derived]
sealed class Second : First { }
sealed class Empty { }

// The same open definitions used by StrategyBasedComWrappers. No OS COM
// activation takes place. Invoking the closed attribute tests static dispatch.
sealed unsafe class Entries : IComExposedClass
{
    public static int Calls;
    public static ComWrappers.ComInterfaceEntry* GetComInterfaceEntries(out int count)
    {
        Calls++;
        count = 0;
        return null;
    }
}

[ComExposedClass<Entries>]
sealed class Exposed { }

sealed unsafe class InterfaceInfo : IIUnknownInterfaceType
{
    public static Guid Iid => new("6d423c45-ec30-493d-9d1d-327c3723d224");
    public static void** ManagedVirtualMethodTable => null;
}

[IUnknownDerived<InterfaceInfo, Exposed>]
interface IContract { }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static IComExposedDetails? GetClassDetails(RuntimeTypeHandle handle)
        => (IComExposedDetails?)Type.GetTypeFromHandle(handle)!.GetCustomAttribute(typeof(ComExposedClassAttribute<>));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IIUnknownDerivedDetails? GetInterfaceDetails(RuntimeTypeHandle handle)
        => (IIUnknownDerivedDetails?)Type.GetTypeFromHandle(handle)!.GetCustomAttribute(typeof(IUnknownDerivedAttribute<,>));

    static unsafe void Main(string[] args)
    {
        if (!typeof(First).IsDefined(typeof(MetadataOnlyAttribute<>), false)
            || typeof(Empty).IsDefined(typeof(MetadataOnlyAttribute<>), false))
            throw new Exception("Open definition presence");
        var declared = typeof(First).GetCustomAttributes(typeof(NoteAttribute<>), false);
        var single = typeof(First).GetCustomAttribute(typeof(NoteAttribute<>));
        var none = typeof(Empty).GetCustomAttributes(typeof(NoteAttribute<>), false);
        // CoreCLR returns Attribute[] for an open filter. NativeAOT on .NET 11
        // returns object[]. The runner separately enforces CoreCLR's exact shape.
        var arrayType = declared.GetType();
        if (none.GetType() != arrayType || arrayType != typeof(Attribute[]) && arrayType != typeof(object[]))
            throw new Exception("Open attribute array type");
        if (args.Length == 1 && args[0] == "--typed" && arrayType != typeof(Attribute[]))
            throw new Exception("Expected an Attribute array");
        if (none.Length != 0 || declared.Length != 1 || declared[0] is not NoteAttribute<int> { Id: 7, Extra: 3 }
            || single is not NoteAttribute<int> { Id: 7, Extra: 3 } || ReferenceEquals(single, declared[0]))
            throw new Exception("Materialized closed attribute");
        var inherited = typeof(Second).GetCustomAttributes(typeof(NoteAttribute<>), true);
        if (inherited.Length != 2 || inherited[0] is not DerivedAttribute { Id: 13 }
            || inherited[1] is not NoteAttribute<int> { Id: 7 }
            || typeof(Second).GetCustomAttributes(typeof(NoteAttribute<int>), false).Length != 0)
            throw new Exception("Derived and inherited attributes");
        try
        {
            _ = typeof(Second).GetCustomAttribute(typeof(NoteAttribute<>), true);
            throw new Exception("Missing ambiguity");
        }
        catch (AmbiguousMatchException) { }

        var details = GetClassDetails(typeof(Exposed).TypeHandle);
        if (details == null || details.GetComInterfaceEntries(out int count) != null || count != 0 || Entries.Calls != 1)
            throw new Exception("Exposed class static dispatch");
        var contract = GetInterfaceDetails(typeof(IContract).TypeHandle);
        if (contract == null || contract.Implementation != typeof(Exposed)
            || contract.Iid != new Guid("6d423c45-ec30-493d-9d1d-327c3723d224"))
            throw new Exception("Interface static dispatch");
        Console.WriteLine("Open generic attributes passed");
    }
}
