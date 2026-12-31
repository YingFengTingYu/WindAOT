using System;
using System.Runtime.CompilerServices;

static class Program
{
    struct Payload
    {
        private readonly long _first, _last;

        public Payload() => _first = _last = 1;

        public override string ToString() => _first == 0 && _last == 0 ? "zero" : "initialized";
    }

    static Type s_hidden = typeof(Payload?);

    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        object first = RuntimeHelpers.GetUninitializedObject(s_hidden);
        Check(first.ToString() == "zero", "uninitialized payload and virtual dispatch");
        Check(first.GetType() == Nullable.GetUnderlyingType(s_hidden), "underlying type identity");
        Check(!ReferenceEquals(first, RuntimeHelpers.GetUninitializedObject(s_hidden)), "fresh box");
        object number = RuntimeHelpers.GetUninitializedObject(typeof(int?));
        Check(number is int i && i == 0, "primitive underlying type");
        try
        {
            RuntimeHelpers.GetUninitializedObject(typeof(Nullable<>));
            throw new Exception("accepted open type");
        }
        catch (MemberAccessException) { Console.WriteLine("PASS open type rejected"); }
        return 100;
    }
}
