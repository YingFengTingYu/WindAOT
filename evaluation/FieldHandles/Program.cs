using System.Linq.Expressions;
using System.Reflection;

static class Program
{
    static void Main(string[] args)
    {
        var x = new Plain { Value = 21 };
        Expression<Func<Plain, int>> read = item => item.Value;
        var field = (FieldInfo)((MemberExpression)read.Body).Member;
        var handle = field.FieldHandle;
        Require(Equals(field, FieldInfo.GetFieldFromHandle(handle)), "field identity");
        Require(Equals(field, FieldInfo.GetFieldFromHandle(handle, typeof(Plain).TypeHandle)), "owner");
        Require((int)field.GetValue(x)! == 21, "read");
        field.SetValue(x, 42);
        Require(read.Compile()(x) == 42, "compiled read");
        Console.WriteLine("field OK");

        Capture("first");
        Generic<string>("one", "two");
        Generic<object>("three", "four");
        Generic<int>(3, 4);
        Require(Box<string>.Shared == "one" && Equals(Box<object>.Shared, "three"), "shared static storage");

        var inherited = typeof(Derived).GetField(nameof(Plain.Value))!;
        var rebound = FieldInfo.GetFieldFromHandle(inherited.FieldHandle);
        Require(rebound.DeclaringType == typeof(Plain) && rebound.ReflectedType == typeof(Plain), "inherited view");
        Require(handle.Equals(inherited.FieldHandle), "same field");
        Require(handle.Value != IntPtr.Zero && !handle.Equals(default(RuntimeFieldHandle)), "handle value");
        var copied = (RuntimeFieldHandle)(object)handle;
        Require(FieldInfo.GetFieldFromHandle(copied) == field, "boxed handle");
        Require(FieldInfo.GetFieldFromHandle(RuntimeFieldHandle.FromIntPtr(handle.Value)) == field, "intptr");

        // Only the second argument names the target instantiation for this lookup.
        var source = typeof(Cell<string>).GetField(nameof(Cell<string>.Item))!.FieldHandle;
        var target = FieldInfo.GetFieldFromHandle(source, typeof(Cell<object>).TypeHandle);
        var instance = new Cell<object> { Item = x };
        Require(target.DeclaringType == typeof(Cell<object>) && target.FieldType == typeof(object), "rebind");
        Require(target.GetValue(instance) == x, "rebound read");
        Require(Flag<string>() == 17 && Flag<object>() == 19, "shared generic body");
        int[] data = [1, 7, 12, 45, 90, 105];
        Require(data[3] == 45, "RVA initializer");
        Console.WriteLine("capture and owner OK");
        if (args is ["--invalid"])
        {
            // CoreCLR rejects all of these. The .NET 11.0.1 NativeAOT runtime
            // currently diverges for invalid inputs. Run this mode separately.
            Invalid(() => FieldInfo.GetFieldFromHandle(default));
            Invalid(() => FieldInfo.GetFieldFromHandle(default, typeof(Plain).TypeHandle));
            Invalid(() => FieldInfo.GetFieldFromHandle(handle, typeof(Unrelated).TypeHandle));
            Invalid(() => FieldInfo.GetFieldFromHandle(typeof(Box<int>).GetField("Value")!.FieldHandle));
            Invalid(() => FieldInfo.GetFieldFromHandle(handle, typeof(Derived).TypeHandle));
            Invalid(() => FieldInfo.GetFieldFromHandle(source, typeof(Cell<int>).TypeHandle));
            var stat = typeof(Box<string>).GetField(nameof(Box<string>.Shared))!.FieldHandle;
            Invalid(() => FieldInfo.GetFieldFromHandle(stat, typeof(Box<object>).TypeHandle));
            Invalid(() => RuntimeFieldHandle.FromIntPtr(IntPtr.Zero), typeof(ArgumentNullException));
            Console.WriteLine("invalid OK");
        }
    }

    static void Capture(string key)
    {
        Expression<Func<string>> read = () => key;
        var body = (MemberExpression)read.Body;
        var target = ((ConstantExpression)body.Expression!).Value;
        var field = (FieldInfo)body.Member;
        Require((string)field.GetValue(target)! == "first", "captured read");
        field.SetValue(target, "second");
        Require(key == "second" && read.Compile()() == key, "captured write");
    }

    static void Generic<T>(T initial, T next)
    {
        var box = new Box<T> { Value = initial };
        Expression<Func<Box<T>, T>> read = item => item.Value;
        var member = (FieldInfo)((MemberExpression)read.Body).Member;
        var owner = typeof(Box<T>);
        var field = FieldInfo.GetFieldFromHandle(member.FieldHandle, owner.TypeHandle);
        Require(field.DeclaringType == owner && field.FieldType == typeof(T), "closed type");
        Require(Equals(field.GetValue(box), initial), "generic read");
        field.SetValue(box, next);
        Require(Equals(read.Compile()(box), next), "generic write");
        Box<T>.Shared = initial;
        Expression<Func<T>> get = () => Box<T>.Shared;
        var stat = (FieldInfo)((MemberExpression)get.Body).Member;
        var closed = FieldInfo.GetFieldFromHandle(stat.FieldHandle, owner.TypeHandle);
        Require(closed.IsStatic && Equals(closed.GetValue(null), initial), "closed static");
        Console.WriteLine("generic OK");
    }

    static int Flag<T>()
    {
        Expression<Func<int>> read = () => PerType<T>.Flag;
        return (int)((FieldInfo)((MemberExpression)read.Body).Member).GetValue(null)!;
    }

    static void Invalid(Action action, Type? expected = null)
    {
        try { action(); }
        catch (ArgumentException e)
        {
            Require(e.GetType() == (expected ?? typeof(ArgumentException)), "wrong exception");
            return;
        }
        throw new InvalidOperationException("Expected invalid field handle");
    }

    static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}

class Plain { public int Value; }
sealed class Derived : Plain;
sealed class Unrelated;
sealed class Cell<T> { public T Item = default!; }
static class PerType<T> { public static int Flag = typeof(T) == typeof(string) ? 17 : 19; }
sealed class Box<T>
{
    public T Value = default!;
    public static T Shared = default!;
}
