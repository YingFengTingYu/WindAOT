using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

static class Program
{
    class Owner
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Called() => 17;
        public static int Named() => 23;
        public static int Dormant() => 29;
    }

    class Other
    {
        public static int Called() => 31;
    }

    class Annotated
    {
        public static int Visible() => 42;
    }

    static Type s_hidden = typeof(Owner);
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
    static Type s_contract = typeof(Annotated);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool FindDynamicName(Type type) => type.GetMethod(string.Format("Dorm{0}", "ant")) != null;

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        bool usage = args.Length == 1 && args[0] == "usage";
        Check(Owner.Called() == 17, "direct call");
        typeof(Owner).GetMethod(nameof(Owner.Named));
        Check(s_hidden.GetMethod(nameof(Owner.Named)) != null, "explicit lookup");
        Check((s_hidden.GetMethod(nameof(Owner.Called)) != null) == usage, "opaque lookup");
        Check(!FindDynamicName(typeof(Owner)), "runtime name on forwarded type");
        var type = args.Length > 1 ? s_hidden : typeof(Other);
        Check(type.GetMethod(nameof(Other.Called)) != null, "known alternative");
        Check(s_contract.GetMethod(nameof(Annotated.Visible)) != null, "annotated field");
        return 100;
    }
}
