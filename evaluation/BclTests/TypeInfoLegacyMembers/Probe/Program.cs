using System.Reflection;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;

internal static class Program
{
    private interface IContract { }
    private abstract class Parent { public int Inherited => 1; public void InheritedMethod() {} }
    private sealed class Child : Parent, IContract
    {
        public Child() {}
        private int Secret => 2;
        private void Hidden() {}
        public void Overload(int x) {}
        public void Overload(string x) {}
    }
    private enum Choice { A }
    private struct Value { }
    private class Generic<T> { }

    // The writer needs to encode calls with TypeInfo as the legacy MemberRef owner.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string LegacyFlags(TypeInfo t) =>
        $"{t.IsGenericType},{t.IsGenericTypeDefinition},{t.IsArray},{t.IsEnum},{t.IsValueType},{t.IsAbstract},{t.IsSealed}";
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyIdentity(TypeInfo t) =>
        t.AsType() == typeof(Child) && t.Assembly == typeof(Child).Assembly
        && t.FullName == typeof(Child).FullName && t.BaseType == typeof(Parent);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyArray(TypeInfo t) => t.GetArrayRank() == 2 && t.GetElementType() == typeof(int);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyGeneric(TypeInfo t) =>
        t.GetGenericTypeDefinition() == typeof(Generic<>) && t.GenericTypeArguments.Length == 1
        && t.GenericTypeArguments[0] == typeof(int) && t.GenericTypeParameters.Length == 0;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyGenericDef(TypeInfo t) =>
        t.GenericTypeArguments.Length == 0 && t.GenericTypeParameters.Length == 1
        && t.GenericTypeParameters[0].Name == "T";
    private static void Require(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Child))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Parent))]
    private static int Main()
    {
        Require(LegacyFlags(typeof(Generic<>).GetTypeInfo()) == "True,True,False,False,False,False,False"
            && LegacyFlags(typeof(Generic<int>).GetTypeInfo()) == "True,False,False,False,False,False,False"
            && LegacyFlags(typeof(int[]).GetTypeInfo()) == "False,False,True,False,False,False,True"
            && LegacyFlags(typeof(Choice).GetTypeInfo()) == "False,False,False,True,True,False,True"
            && LegacyFlags(typeof(Value).GetTypeInfo()) == "False,False,False,False,True,False,True"
            && LegacyFlags(typeof(Parent).GetTypeInfo()) == "False,False,False,False,False,True,False", "flags");
        Require(LegacyIdentity(typeof(Child).GetTypeInfo()), "identity");
        Require(LegacyArray(typeof(int[,]).GetTypeInfo()), "array");
        Require(LegacyGeneric(typeof(Generic<int>).GetTypeInfo()), "generic-instance");
        Require(LegacyGenericDef(typeof(Generic<>).GetTypeInfo()), "generic-definition");
        TypeInfo type = typeof(Child).GetTypeInfo();
        Require(typeof(Parent).GetTypeInfo().IsAssignableFrom(type)
            && !type.IsAssignableFrom(typeof(Parent).GetTypeInfo())
            && type.ImplementedInterfaces.Contains(typeof(IContract)), "assignability");
        Require(type.GetDeclaredProperty("Secret")?.DeclaringType == typeof(Child)
            && type.GetDeclaredProperty("Inherited") == null, "declared-property");
        Require(type.GetDeclaredMethod("Hidden")?.DeclaringType == typeof(Child)
            && type.GetDeclaredMethod("InheritedMethod") == null
            && type.GetDeclaredMethods("Overload").Count() == 2
            && type.DeclaredMethods.Any(m => m.Name == "Hidden")
            && !type.DeclaredMethods.Any(m => m.Name == "InheritedMethod"), "declared-method");
        return 0;
    }
}
