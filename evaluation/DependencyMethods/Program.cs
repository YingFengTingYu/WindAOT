using System.Diagnostics.CodeAnalysis;
using System.Reflection;

static class Operations
{
    public static int Select(int value) => value + 1;
    public static int Select(string value) => -1;
    public static int Cold() => -2;
    public static T Fold<T>(T value) => value;
    public static T Fold<T>(T first, T second) => second;
}

static class Program
{
    [DynamicDependency("Select(System.Int32)", typeof(Operations))]
    [DynamicDependency("Fold``1(``0)", typeof(Operations))]
    static void Main(string[] args)
    {
        // Supply Operations at run time so this enumeration cannot select
        // the other overloads by statically identifying the target type.
        Type owner = Type.GetType(args[0], throwOnError: true)!;
        int results = 0, definitions = 0;
        foreach (MethodInfo method in owner.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var parameters = method.GetParameters();
            if (parameters.Length != 1) continue;
            if (method.Name == nameof(Operations.Select) && parameters[0].ParameterType == typeof(int))
            {
                if (method.IsGenericMethodDefinition || (int)method.Invoke(null, [41])! != 42)
                    throw new InvalidOperationException("Incorrect concrete method");
                results++;
            }
            if (method.Name == nameof(Operations.Fold))
            {
                Type[] arguments = method.GetGenericArguments();
                if (!method.IsGenericMethodDefinition || !method.ContainsGenericParameters || arguments.Length != 1
                    || parameters[0].ParameterType != arguments[0] || method.ReturnType != arguments[0])
                    throw new InvalidOperationException("Incorrect generic method definition");
                try
                {
                    method.Invoke(null, [41]);
                    throw new Exception("An open definition cannot be invoked");
                }
                catch (InvalidOperationException)
                {
                    definitions++;
                }
            }
        }
        if (results != 1 || definitions != 1)
            throw new InvalidOperationException("Missing or repeated method");
        Console.WriteLine("One concrete invocation and one open definition");
    }

    [DynamicDependency(nameof(Operations.Cold), typeof(Operations))]
    static void Unused() { }
}
