using System;
using System.Reflection;
using System.Runtime.CompilerServices;

unsafe static class Program
{
    struct Item { }
    class Holder<T> { public enum Nested { First } }
    class Constrained<T> where T : struct { }
    enum State { Set }

    sealed class ShapeAttribute(Type type) : Attribute
    {
        public Type Type { get; } = type;
        public Type? Generic { get; set; }
        public Type? Nested { get; set; }
        public State[]? States;
    }

    [Shape(typeof(Item*[,]), Generic = typeof(Holder<Item>), Nested = typeof(Holder<int>.Nested),
        States = new[] { State.Set })]
    class Source { }

    [Shape(typeof(int*[]))]
    class Other { }

    static bool HasHandle(Type type)
    {
        try { return type.TypeHandle.Value != IntPtr.Zero; }
        catch (NotSupportedException e) when (e.Message.Contains(type.ToString())) { return false; }
    }

    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        byte data = 23;
        Check((byte)RuntimeHelpers.Box(ref data, typeof(byte).TypeHandle)! == 23, "explicit runtime box");
        var shape = typeof(Source).GetCustomAttribute<ShapeAttribute>()!;
        Check(shape.Type.ToString() == "Program+Item*[,]", "ranked pointer array");
        var pointer = shape.Type.GetElementType()!;
        Check(pointer.IsPointer && pointer.GetElementType()!.Name == "Item", "pointer element");
        Check(!HasHandle(shape.Type), "metadata-only pointer array");
        Check(shape.Generic!.ToString() == "Program+Holder`1[Program+Item]" && !HasHandle(shape.Generic),
            "metadata-only generic");
        Check(shape.States![0] == State.Set && HasHandle(shape.States.GetType()), "enum array");
        Check(!HasHandle(shape.Nested!) && shape.Nested!.IsValueType, "metadata-only nested enum");
        Check(typeof(Constrained<>).GetGenericArguments()[0].IsValueType, "generic value constraint");
        var other = typeof(Other).GetCustomAttribute<ShapeAttribute>()!;
        Check(other.Type == typeof(int*[]) && HasHandle(other.Type), "independent runtime use");
        return 100;
    }
}
