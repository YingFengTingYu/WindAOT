using System.Reflection;
using System.Runtime.CompilerServices;

// No tokens for any of the declaring types, open or closed.
sealed class Box<T>
{
    public class Slot<U>
    {
        public sealed class Item;
    }
}

sealed class Outer
{
    public class Middle
    {
        public sealed class Leaf<T>;
    }
}

static class Program
{
    static int checks;

    static void Check(bool value)
    {
        if (!value) throw new Exception("Nested type check " + (checks + 1));
        ++checks;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Owner(Type t)
    {
        Check(t.IsNested);
        return t.GetTypeInfo().DeclaringType ?? throw new Exception("Missing owner of " + t);
    }

    static int Main()
    {
        Type slot = Owner(typeof(Box<string>.Slot<int>.Item));
        Check(slot.IsGenericTypeDefinition && slot.Name == "Slot`1");
        Type[] parameters = slot.GetGenericArguments();
        Console.WriteLine($"Slot has {parameters.Length} formal parameters and {slot.GenericTypeArguments.Length} actual type arguments");
        Check(parameters.Length == 2 && slot.GenericTypeArguments.Length == 0);
        Check(parameters[0].DeclaringType == slot && parameters[0].GenericParameterPosition == 0);
        Check(parameters[1].DeclaringType == slot && parameters[1].GenericParameterPosition == 1);
        Check(slot == Owner(typeof(Box<int>.Slot<string>.Item)));
        Check(slot == Owner(typeof(Box<>.Slot<>.Item)));
        Type outer = Owner(slot);
        Check(outer.Name == "Box`1" && outer.IsGenericTypeDefinition);
        Check(outer.DeclaringType == null && !outer.IsNested);
        Type middle = Owner(typeof(Outer.Middle.Leaf<Guid>));
        Check(middle.Name == "Middle" && !middle.IsGenericType);
        Type top = Owner(middle);
        Check(top.Name == "Outer" && top.DeclaringType == null);
        Check(typeof(int[]).DeclaringType == null);
        Console.WriteLine("Nested type owners passed " + checks);
        return 100;
    }
}
