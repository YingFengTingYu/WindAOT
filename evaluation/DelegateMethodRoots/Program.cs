using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private delegate int Measured(int n);
    private delegate int Opaque(int n);
    private delegate int Generic<T>(int n);
    private delegate int Other<T>(int n);
    private delegate int Closed<T>(int n);
    private delegate int Extension(int n);

    private static class Operations
    {
        public static int Square(int n) => n * n;
        public static int Cube(int n) => n * n * n;
        public static int Negate(int n) => -n;
        public static int Add(int n) => n + 1;
        public static int Subtract(int n) => n - 1;
        public static int Zero(int n) => 0;
        public static int Double(int n) => n + n;
        public static int Third(int n) => n / 3;
        public static int Half(int n) => n / 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Measured Select(bool square) => square ? Operations.Square : Operations.Cube;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Generic<T> AddOne<T>() => Operations.Add;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Other<T> SubtractOne<T>() => Operations.Subtract;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Extension GetZero() => Operations.Zero;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Closed<string> GetThird() => Operations.Third;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodInfo Read<T>() => AddOne<T>().Method;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Lookup(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public);

    public static int Main()
    {
        var type = Lookup(typeof(Program), nameof(Operations));
        if (type == null) return 1;
        var square = Select(true);
        var cube = Select(false);
        if (square(4) != 16 || cube(3) != 27 || square == cube || square != Select(true)) return 2;
        if (square.Method != type.GetMethod(nameof(Operations.Square))) return 3;
        if (type.GetMethod(nameof(Operations.Cube)) == null) return 4;
        if (Read<string>() != type.GetMethod(nameof(Operations.Add))) return 5;
        if (GetZero().GetMethodInfo() != type.GetMethod(nameof(Operations.Zero))) return 6;
        Opaque other = Operations.Negate;
        Opaque sameTarget = Operations.Square;
        if (other(3) != -3 || other == sameTarget || sameTarget(4) != 16) return 7;
        if (SubtractOne<string>()(3) != 2) return 8;
        if (type.GetMethod(nameof(Operations.Negate)) != null) return 9;
        if (type.GetMethod(nameof(Operations.Subtract)) != null) return 10;
        Generic<int> another = Operations.Double;
        Closed<int> distinct = Operations.Half;
        if (another(3) != 6 || distinct(4) != 2) return 11;
        if (GetThird().Method != type.GetMethod(nameof(Operations.Third))) return 12;
        // A read through Generic<T> can cover any T. The closed read on
        // Closed<string> has a specific canonical form, unlike Closed<int>.
        if (type.GetMethod(nameof(Operations.Double)) == null) return 13;
        if (type.GetMethod(nameof(Operations.Half)) != null) return 14;
        Console.WriteLine("Delegate target metadata passed");
        return 100;
    }
}
