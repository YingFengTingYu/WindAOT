using System.Reflection;
using System.Runtime.CompilerServices;

internal static partial class Program
{
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class ProbeAttribute(string name) : Attribute
    {
        public string Name { get; } = name;
    }

    private sealed class Sample<T>(T value)
    {
        public T Value { get; } = value;

        [Probe("echo")]
        public U Echo<U>(U item) => item;

        public int Increment(ref int count)
        {
            GC.Collect();
            return checked(++count);
        }
    }

    private static void CheckFeature(string name, bool direct)
    {
        PropertyInfo property = typeof(RuntimeFeature).GetProperty(name)!;
        MethodInfo getter = property.GetMethod!;
        Func<bool> read = getter.CreateDelegate<Func<bool>>();
        Check((bool)getter.Invoke(null, null)! == direct && read() == direct &&
            (bool)property.GetValue(null)! == direct, name);
    }

    private static void Reflection()
    {
        bool supported = RuntimeFeature.IsDynamicCodeSupported;
        bool compiled = RuntimeFeature.IsDynamicCodeCompiled;
        CheckFeature(nameof(RuntimeFeature.IsDynamicCodeSupported), supported);
        CheckFeature(nameof(RuntimeFeature.IsDynamicCodeCompiled), compiled);
        Console.WriteLine($"PASS RuntimeFeature dynamic code supported={supported} compiled={compiled}");

        Type sampleType = typeof(Sample<>).MakeGenericType(typeof(string));
        Check(sampleType == typeof(Sample<string>) && sampleType.Assembly == typeof(Program).Assembly,
            "closed generic type");
        object instance = Activator.CreateInstance(sampleType, ["sample"])!;
        Check((string)sampleType.GetProperty(nameof(Sample<string>.Value))!.GetValue(instance)! == "sample",
            "activation and property");
        var definition = sampleType.GetMethod(nameof(Sample<string>.Echo))!;
        Check(definition.IsGenericMethodDefinition && definition.GetCustomAttribute<ProbeAttribute>()?.Name == "echo",
            "generic method attribute");
        var closed = definition.MakeGenericMethod(typeof(int));
        Check((int)closed.Invoke(instance, [42])! == 42 && closed.CreateDelegate<Func<int, int>>(instance)(19) == 19,
            "generic method and delegate");

        var method = sampleType.GetMethod(nameof(Sample<string>.Increment))!;
        var invoker = MethodInvoker.Create(method);
        object?[] args = [40];
        Check((int)invoker.Invoke(instance, args.AsSpan())! == 41 && (int)args[0]! == 41, "cached invoker byref");
        Check((int)invoker.Invoke(instance, args.AsSpan())! == 42 && (int)args[0]! == 42, "invoker reuse");
        args[0] = int.MaxValue;
        try { method.Invoke(instance, args); throw new InvalidOperationException("reflection exception missing"); }
        catch (TargetInvocationException e)
        {
            Check(e.InnerException is OverflowException && (int)args[0]! == int.MaxValue, "wrapped invocation failure");
        }
        Console.WriteLine("PASS reflection generic attribute delegate byref");
    }
}
