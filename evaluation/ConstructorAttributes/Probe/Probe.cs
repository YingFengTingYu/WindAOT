using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ConstructorProbe;

[AttributeUsage(AttributeTargets.Constructor)]
public sealed class FlagAttribute : Attribute
{
    public FlagAttribute() => Reader.Created++;
}

public static class Reader
{
    public static int Created;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Flagged(ConstructorInfo constructor) =>
        constructor.IsDefined(typeof(FlagAttribute), false);
}
