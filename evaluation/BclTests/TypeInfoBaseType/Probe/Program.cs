using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private class Parent { }
    private sealed class Child : Parent { }
    private struct Value { }
    private enum Choice { A }
    private interface IContract { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Modern(Type type) => type.BaseType;

    // The fixture writer retargets the MemberRef to the inherited TypeInfo
    // getter spelling used by older reference assemblies (e.g. xUnit v2).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Legacy(TypeInfo type) => type.BaseType;

    private static int Main()
    {
        (Type Type, Type? Expected)[] cases =
        [
            (typeof(Child), typeof(Parent)),
            (typeof(Parent), typeof(object)),
            (typeof(object), null),
            (typeof(IContract), null),
            (typeof(Value), typeof(ValueType)),
            (typeof(Choice), typeof(Enum)),
            (typeof(int[]), typeof(Array)),
            (typeof(string), typeof(object))
        ];

        foreach (var test in cases)
        {
            Type? modern = Modern(test.Type);
            Type? legacy = Legacy(test.Type.GetTypeInfo());
            if (modern != test.Expected || legacy != test.Expected)
            {
                Console.WriteLine("FAIL " + test.Type.FullName + ": Type=" + modern + ", TypeInfo=" + legacy);
                return 1;
            }
            Console.WriteLine("PASS " + test.Type.FullName);
        }
        return 0;
    }
}
