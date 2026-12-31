using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

unsafe struct UnknownTable
{
    public delegate* unmanaged[MemberFunction]<void*, Guid*, void**, int> Query;
    public delegate* unmanaged[MemberFunction]<void*, uint> Add;
    public delegate* unmanaged[MemberFunction]<void*, uint> Release;
}

static unsafe class UnknownMethods
{
    [FixedAddressValueType] public static readonly UnknownTable Values = default;
    static UnknownMethods() => ComWrappers.GetIUnknownImpl(
        out *(nint*)&((UnknownTable*)Unsafe.AsPointer(ref Values))->Query,
        out *(nint*)&((UnknownTable*)Unsafe.AsPointer(ref Values))->Add,
        out *(nint*)&((UnknownTable*)Unsafe.AsPointer(ref Values))->Release);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Enter() => 100;
}

static class CopiedUnknown
{
    public static readonly UnknownTable Values;
    static CopiedUnknown() => Values = UnknownMethods.Values;
}
