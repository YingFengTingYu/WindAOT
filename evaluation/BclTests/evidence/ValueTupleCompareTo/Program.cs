using System.Collections;
static class Program {
    static void Check(object value) {
        try { ((IComparable)value).CompareTo("other"); Console.WriteLine("WRONG"); }
        catch (ArgumentException e) { Console.WriteLine(e.ParamName + ":" + e.Message); }
        try { ((IStructuralComparable)value).CompareTo("other", Comparer.Default); Console.WriteLine("WRONG"); }
        catch (ArgumentException e) { Console.WriteLine(e.ParamName + ":" + e.Message); }
    }
    static void Main() {
        Check(default(ValueTuple)); Check(ValueTuple.Create(1)); Check((1,"two")); Check((1,2,3));
        Check((1,2,3,4,5,6,7,8));
        Console.WriteLine(((IComparable)(1,2)).CompareTo((1,2)));
        Console.WriteLine(((IComparable)(1,2)).CompareTo(null));
    }
}
