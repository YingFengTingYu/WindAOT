using System;
using System.Runtime.CompilerServices;

static class Program
{
    interface ICreator { object Build(); }
    sealed class Creator<T> : ICreator where T : class, new()
    {
        public object Build() => new T();
    }

    interface IRegistration<TKey, TValue> where TValue : new() { }
    struct Key { }
    sealed class Payload<TKey> { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Value<T>() => typeof(T).GetGenericArguments()[1];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Forward<TKey>() => Value<IRegistration<TKey, Payload<TKey>>>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ICreator Activate(Type value) =>
        (ICreator)Activator.CreateInstance(typeof(Creator<>).MakeGenericType(value));

    static int Main()
    {
        Type type = Forward<Key>();
        var creator = Activate(type);
        if (creator.Build().GetType() != type) throw new Exception("wrong projection");
        Console.WriteLine("PASS generic argument projection and activation");
        return 100;
    }
}
