using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodInfo? Lookup(Assembly assembly) => assembly.EntryPoint;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Main(string[] args)
    {
        if (args.Length != 0) return args[0] == "again" ? 53 : 1;
        var main = Lookup(Assembly.GetEntryAssembly()!)!;
        Check(main != null, "entry method");
        Check(main!.DeclaringType == typeof(Program) && main.Name == "Main", "declaring type and name");
        Check(main.IsPrivate && main.IsStatic && main.ReturnType == typeof(int), "attributes");
        var parameters = main.GetParameters();
        Check(parameters.Length == 1 && parameters[0].ParameterType == typeof(string[]), "signature");
        Check(main.Equals(MethodBase.GetCurrentMethod()), "same method as caller");
        Check(main.Equals(Lookup(typeof(Program).Assembly)), "same method from type");
        Check((int)main.Invoke(null, new object[] { new string[] { "again" } })! == 53, "recursive invocation");
        Check(Lookup(typeof(object).Assembly) == null, "core library");
        var other = Lookup(typeof(Other.Bootstrap).Assembly);
        Check(other?.DeclaringType == typeof(Other.Bootstrap), "referenced executable");
        Check(other != main && other!.GetParameters().Length == 0, "independent signature");
        Check((int)other!.Invoke(null, null)! == 37, "referenced invocation");
        try
        {
            Lookup(null!);
            throw new Exception("null receiver");
        }
        catch (NullReferenceException) { Check(true, "null receiver"); }
        return 100;
    }
}
