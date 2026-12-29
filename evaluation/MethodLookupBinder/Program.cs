using System.Reflection;

const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;
const BindingFlags Exact = Public | BindingFlags.ExactBinding;

// Keep all overloads available. This exercises selection independently of trimming.
_ = typeof(Methods).GetMethods();
_ = typeof(Parent).GetMethods();
_ = typeof(Leaf).GetInterfaces();

Lookup("Wide", "Int64", [typeof(int)]);
Lookup("Wide", "-", [typeof(int)], Exact);
Lookup("Wide", "Int64", [typeof(int)], Exact | BindingFlags.InvokeMethod);
Lookup("Wide", "Int64", [typeof(long)], Exact);
Lookup("Wide", "-", [typeof(double)]);
Lookup("Wide", "-", [typeof(bool)]);
Lookup("Char", "-", [typeof(ushort)]);
Lookup("Number", "Int16", [typeof(byte)]);
Lookup("Number", "Int64", [typeof(int)]);
Lookup("Number", "Object", [typeof(string)]);
Lookup("Two", "?", [typeof(int), typeof(int)]);
Lookup("Ref", "Parent", [typeof(Leaf)]);
Lookup("Ref", "-", [typeof(Leaf)], Exact);
Lookup("Ref", "Object", [typeof(string)]);
Lookup("Iface", "ILeft", [typeof(Leaf)]);
Lookup("Either", "?", [typeof(Leaf)]);
Lookup("Array", "Object[]", [typeof(string[])]);
Lookup("Generic", "Int32", [typeof(short)]);
Lookup("Generic", "Int32", [typeof(short)], Public, 1);
Lookup("Generic", "Int64", [typeof(short)], Public, 0);
Lookup("Generic", "-", [typeof(short)], Public, 2);
Lookup("Collision", "?", [typeof(int)]);
Lookup("Open", "-", [typeof(string)]);
Lookup("ByRef", "-", [typeof(int)]);
Lookup("ByRef", "Int32&", [typeof(int).MakeByRefType()]);
Lookup("Referent", "UInt32&", [typeof(int).MakeByRefType()]);
Lookup("Referent", "-", [typeof(int).MakeByRefType()], Exact);
Lookup("Referent", "UInt32&", [typeof(uint).MakeByRefType()], Exact);
Lookup("Hidden", "Int64", [typeof(int)]);
Lookup("BaseOnly", "Int64", [typeof(int)]);
Lookup("BaseOnly", "-", [typeof(int)], Public | BindingFlags.DeclaredOnly);

_ = typeof(Constructed).GetConstructors(Public | BindingFlags.NonPublic);
Constructor("Int64", [typeof(int)]);
Constructor("Int16", [typeof(byte)]);
Constructor("Int64", [typeof(long)]);
Constructor("Object", [typeof(bool)]);
Constructor("Parent", [typeof(Leaf)]);
Constructor("Object[]", [typeof(string[])]);
Constructor("?", [typeof(int), typeof(int)]);
Constructor("?", [typeof(Leaf), typeof(byte)]);
Constructor("UInt32&", [typeof(uint).MakeByRefType()]);
Constructor("-", [typeof(int)], Exact);
Constructor("-", [typeof(Leaf)], Exact);
Constructor("-", [typeof(int)], Exact | BindingFlags.InvokeMethod);
Constructor("Int64", [typeof(long)], Exact);
Constructor("String", [typeof(string)], BindingFlags.NonPublic | BindingFlags.Instance);
Constructor("Object", [typeof(string)]);
Constructor("-", [typeof(string)], BindingFlags.Public | BindingFlags.Static);

// GetConstructor uses the default binder too, but ExactBinding still
// requires an identity match in the presence of the InvokeMethod flag.
static void Constructor(string expected, Type[] types, BindingFlags flags = Public)
{
    string actual;
    try
    {
        var ctor = typeof(Constructed).GetConstructor(flags, null, types, null);
        actual = ctor == null ? "-" : ctor.GetParameters()[0].ParameterType.Name;
    }
    catch (AmbiguousMatchException)
    {
        actual = "?";
    }
    Console.WriteLine($".ctor({types[0].Name})/{types.Length}/{(int)flags}: {actual}");
    if (actual != expected)
        Environment.ExitCode = 1;
}

static void Lookup(string name, string expected, Type[] types, BindingFlags flags = Public, int arity = -1)
{
    string actual;
    try
    {
        MethodInfo? method = arity < 0
            ? typeof(Methods).GetMethod(name, flags, null, types, null)
            : typeof(Methods).GetMethod(name, arity, flags, null, types, null);
        actual = method == null ? "-" : method.GetParameters()[0].ParameterType.Name;
        if (method != null && name == "Hidden" && method.DeclaringType != typeof(Methods))
            actual = "base";
    }
    catch (AmbiguousMatchException)
    {
        actual = "?";
    }
    Console.WriteLine($"{name}({types[0].Name})/{arity}/{(int)flags}: {actual}");
    if (actual != expected)
        Environment.ExitCode = 1;
}

public interface ILeft { }
public interface IRight { }
public class Parent
{
    public void BaseOnly(long value) { }
    public void Hidden(long value) { }
}
public class Leaf : Parent, ILeft, IRight { }
public sealed class Constructed
{
    public Constructed(object value) { }
    public Constructed(short value) { }
    public Constructed(long value) { }
    public Constructed(Parent value) { }
    public Constructed(object[] value) { }
    public Constructed(ref uint value) { }
    public Constructed(long x, int y) { }
    public Constructed(int x, long y) { }
    public Constructed(ILeft value, byte other) { }
    public Constructed(IRight value, byte other) { }
    private Constructed(string value) { }
}
public class Methods : Parent
{
    public new void Hidden(long value) { }
    public void Wide(long value) { }
    public void Char(char value) { }
    public void Number(object value) { }
    public void Number(long value) { }
    public void Number(short value) { }
    public void Two(long x, int y) { }
    public void Two(int x, long y) { }
    public void Ref(object value) { }
    public void Ref(Parent value) { }
    public void Iface(object value) { }
    public void Iface(ILeft value) { }
    public void Either(ILeft value) { }
    public void Either(IRight value) { }
    public void Array(object[] value) { }
    public void Generic<T>(int value) { }
    public void Generic(long value) { }
    public void Collision(int value) { }
    public void Collision<T>(int value) { }
    public void Open<T>(T value) { }
    public void ByRef(ref int value) { }
    public void Referent(ref uint value) { }
    public void Referent(object value) { }
}
