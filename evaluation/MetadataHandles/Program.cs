using System;
using System.Reflection;
using System.Runtime.CompilerServices;

sealed class OnTypeAttribute : Attribute { }
sealed class OnMethodAttribute : Attribute { }
sealed class ConstructedAttribute : Attribute { }

[OnType]
static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type? Find(string name) => Type.GetType(name);

    [OnMethod, Constructed]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Identity() => MethodBase.GetCurrentMethod()!.Name;

    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        Check(Identity() == nameof(Identity), "method identity");
        Check(Find(nameof(OnTypeAttribute)) != null, "attribute on visible type");
        Check(Find(nameof(OnMethodAttribute)) == null, "unread method attribute");
        var marker = new ConstructedAttribute();
        Check(Find(nameof(ConstructedAttribute)) == marker.GetType(), "independent attribute use");
        return 100;
    }
}
