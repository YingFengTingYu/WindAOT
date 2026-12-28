using System.Runtime.InteropServices;

internal interface IValue
{
    int Read();
}

[DynamicInterfaceCastableImplementation]
internal interface IPositive : IValue
{
    int IValue.Read() => ((DynamicValue)(object)this).Value;
}

[DynamicInterfaceCastableImplementation]
internal interface INegative : IValue
{
    int IValue.Read() => -((DynamicValue)(object)this).Value;
}

internal interface IUnmarked : IValue
{
    int IValue.Read() => 99;
}

internal sealed class InvalidValue : IDynamicInterfaceCastable
{
    public bool IsInterfaceImplemented(RuntimeTypeHandle iface, bool throwing) => iface.Equals(typeof(IValue).TypeHandle);
    public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle iface) => typeof(IUnmarked).TypeHandle;
}

internal sealed class DynamicValue(int value) : IDynamicInterfaceCastable
{
    internal readonly int Value = value;
    public bool IsInterfaceImplemented(RuntimeTypeHandle iface, bool throwing)
    {
        if (!iface.Equals(typeof(IValue).TypeHandle)) return false;
        if (Value == 0 && throwing) throw new NotSupportedException("rejected by instance");
        return Value != 0;
    }

    public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle iface) =>
        Value == 1 ? typeof(IPositive).TypeHandle : typeof(INegative).TypeHandle;

    internal static void Verify()
    {
        object first = new DynamicValue(1), second = new DynamicValue(2), missing = new DynamicValue(0);
        if (missing is IValue) throw new Exception("Rejected dynamic type test succeeded");
        if (first is not IValue a || second is not IValue b) throw new Exception("Implemented interface not recognized");
        if (!ReferenceEquals(first, a)) throw new Exception("Dynamic receiver identity");
        int left = a.Read(), right = b.Read(), repeat = a.Read();
        if (left != 1 || right != -2 || repeat != 1)
            throw new Exception($"Dynamic interface dispatch returned {left}, {right}, {repeat}");
        if (!typeof(IValue).IsInstanceOfType(first)) throw new Exception("Dynamic IsInstanceOfType");
        if (typeof(IValue).IsAssignableFrom(typeof(DynamicValue))) throw new Exception("Dynamic IsAssignableFrom");
        Func<int> read = b.Read;
        if (read() != -2) throw new Exception("Dynamic delegate");
        try { _ = (IValue)missing; throw new Exception("Missing cast accepted"); }
        catch (NotSupportedException) { }
        object invalid = new InvalidValue();
        try { _ = ((IValue)invalid).Read(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Unmarked implementation accepted");
    }
}
