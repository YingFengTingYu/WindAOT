using System;
using System.Runtime.CompilerServices;

public static class Types<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type Get() => typeof(T);
}
