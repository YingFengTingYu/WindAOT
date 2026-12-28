using System.Runtime.CompilerServices;

internal class Model
{
    private List<string> words = new();
    private Model(int number) => words.Add(number.ToString());
    private int Offset(int number) => words.Count + number;
}

internal struct Value
{
    public int Number;
    public Value(int n) => Number = n;
}

internal static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Offset")]
    private static extern uint WrongResult(Model target, int n);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Offset")]
    private static extern int WrongArgument(Model target, uint n);
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Offset")]
    private static extern int WrongStatic(Model target, int n);
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern Model WrongConstructor(uint n);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "words")]
    private static extern ref List<int> WrongField(Model target);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "words")]
    private static extern ref List<string> WrongOwner([UnsafeAccessorType("Model, OtherModule")] object target);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Number")]
    private static extern ref int CopyReceiver(Value target);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Number")]
    private static extern ref uint WrongValueField(ref Value target);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "words")]
    private static extern ref List<string> ByRefClass(ref Model target);

    private static void Copy() => Console.WriteLine(CopyReceiver(new Value(1)));
    private static void TypeMismatch() { Value v = new(2); Console.WriteLine(WrongValueField(ref v)); }
    private static void Reference() { Model m = null!; Console.WriteLine(ByRefClass(ref m).Count); }
    private static void Result() => Console.WriteLine(WrongResult(null!, 1));
    private static void Argument() => Console.WriteLine(WrongArgument(null!, 1));
    private static void Static() => Console.WriteLine(WrongStatic(null!, 1));
    private static void Constructor() => Console.WriteLine(WrongConstructor(1).GetHashCode());
    private static void Field() => Console.WriteLine(WrongField(null!).Count);
    private static void Owner() => Console.WriteLine(WrongOwner(null!).Count);

    private static void Main()
    {
        Result();
        Argument();
        Static();
        Constructor();
        Field();
        Owner();
        Copy();
        TypeMismatch();
        Reference();
    }
}
