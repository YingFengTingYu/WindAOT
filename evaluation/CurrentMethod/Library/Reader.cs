using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace CallerLibrary;

[AttributeUsage(AttributeTargets.Method)]
sealed class LabelAttribute(int number) : Attribute
{
    internal int Number { get; } = number;
}

public static class Reader<T>
{
    [Label(31), MethodImpl(MethodImplOptions.NoInlining)]
    static int Read<U>() => MethodBase.GetCurrentMethod()!.GetCustomAttribute<LabelAttribute>()!.Number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodBase Hidden() => MethodBase.GetCurrentMethod()!;

    public static int Number => Read<T>();
    public static MethodBase Method => Hidden();
}
