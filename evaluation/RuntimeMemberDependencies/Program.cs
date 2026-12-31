using System;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    static int s_created;
    struct Element
    {
        public Element() => s_created++;
    }

    struct Unrelated
    {
        public Unrelated() => s_created++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Constructors(Type type) => type.GetConstructors().Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Array Allocate(int count) => new Element[count];

    class Source
    {
        public event EventHandler<int> Changed { add { } remove { } }
    }

    static EventInfo s_event = typeof(Source).GetEvent(nameof(Source.Changed));

    static int Main()
    {
        bool initialized = false, invoked = false;
        try
        {
            Allocate(0).Initialize();
            if (s_created != 0) throw new Exception("empty array initialized");
            Allocate(4).Initialize();
            if (s_created != 4) throw new Exception("constructor count " + s_created);
            initialized = true;
            Console.WriteLine("PASS runtime array initialization");
        }
        catch (Exception e) { Console.WriteLine(e); }
        try
        {
            var method = s_event.EventHandlerType.GetMethod("Invoke");
            if (method?.Name != "Invoke" || method.GetParameters().Length != 2)
                throw new Exception("missing event delegate signature");
            invoked = true;
            Console.WriteLine("PASS event delegate signature");
        }
        catch (Exception e) { Console.WriteLine(e); }
        if (!initialized || !invoked) throw new Exception("missing runtime member");
        if (Constructors(typeof(Unrelated)) != 0) throw new Exception("unrelated constructor");
        Console.WriteLine("PASS unrelated constructor hidden");
        return 100;
    }
}
