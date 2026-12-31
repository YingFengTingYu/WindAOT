using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

internal static class Program
{
    private sealed class Unallocated;
    private sealed class InDictionary;
    private sealed class Closed<T>;
    private sealed class Constructed;
    private sealed class Annotated
    {
        public Annotated() => throw new Exception("Unexpected constructor call");
        public override int GetHashCode() => 42;
    }
    private sealed class Direct
    {
        public override int GetHashCode() => 17;
    }
    private struct Payload<T>
    {
        public override int GetHashCode() => 23;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type Unannotated() => typeof(Unallocated);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type Indirect<T>() => typeof(T);

    [MethodImpl(MethodImplOptions.NoInlining)]
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
    private static Type Contract() => typeof(Annotated);

    private static int Main()
    {
        if (RuntimeHelpers.GetUninitializedObject(typeof(Direct)).GetHashCode() != 17) return 1;
        if (RuntimeHelpers.GetUninitializedObject(Contract()).GetHashCode() != 42) return 2;
        if (RuntimeHelpers.GetUninitializedObject(Indirect<Payload<object>>()).GetHashCode() != 23) return 3;
        object used = RuntimeHelpers.GetUninitializedObject(Indirect<Constructed>());
        if (used.GetType() != new Constructed().GetType()) return 4;
        if (Unannotated().Name != nameof(Unallocated) || Indirect<InDictionary>().Name != nameof(InDictionary))
            return 5;
        try
        {
            RuntimeHelpers.GetUninitializedObject(Unannotated());
            return 6;
        }
        catch (NotSupportedException) { }
        try
        {
            RuntimeHelpers.GetUninitializedObject(Indirect<InDictionary>());
            return 7;
        }
        catch (NotSupportedException) { }
        try
        {
            RuntimeHelpers.GetUninitializedObject(Indirect<Closed<object>>());
            return 8;
        }
        catch (NotSupportedException) { }
        Console.WriteLine("Metadata-only allocations passed");
        return 100;
    }
}
