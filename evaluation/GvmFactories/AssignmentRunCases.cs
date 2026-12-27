#nullable enable
using System;

// Repeated generic dispatch must preserve the order of partially completed field writes.
internal static class AssignmentRunCases
{
    private const string Expected = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdekmnpqrstuvwxyz0123456789ABCDEFFGHI";
    private static int keys;
    private static int stop;
    private static bool stopInKey;
    private static Batch? published;
#if ASSIGNMENT_RUN_EH
    private static int exits;
#endif

    private sealed class Interrupted : Exception { }

    private readonly struct Key
    {
        public readonly string Side;
        public readonly string Name;
        public Key(string side, string name)
        {
            Validate(side, name);
            Side = side;
            Name = name;
#if ASSIGNMENT_RUN_EXTRA_RECEIVER
            Observe(in this);
#endif
        }

        private static void Validate(string side, string name)
        {
            int i = keys++;
            if (side != (i < 32 ? "L" : "R") || name.Length != 1 || name[0] != Expected[i])
                throw new InvalidOperationException("Key order changed");
            if (stopInKey && i == stop) throw new Interrupted();
        }

#if ASSIGNMENT_RUN_EXTRA_RECEIVER
        private static void Observe(in Key value)
        {
            if (value.Side.Length == 0) throw new InvalidOperationException();
        }
#endif
    }

    private abstract class Item
    {
        public readonly int Index;
        protected Item(int index) => Index = index;
    }

    private sealed class First : Item { public First(int index) : base(index) { } }
    private sealed class Second : Item { public Second(int index) : base(index) { } }
    private interface ISource { T Get<T>(Key key) where T : Item; }

    private sealed class Source : ISource
    {
        public int Calls;

        public T Get<T>(Key key) where T : Item
        {
            int i = Calls++;
            if (keys != i + 1 || key.Side != (i < 32 ? "L" : "R") || key.Name[0] != Expected[i]
                || typeof(T) != (i < 32 ? typeof(First) : typeof(Second)))
                throw new InvalidOperationException("Wrong call order, argument or closed method");
            if (i == 17 || i == 53)
            {
                GC.Collect();
                published!.CheckPrefix(i);
            }
            if (!stopInKey && i == stop) throw new Interrupted();
            Item result = i < 32 ? new First(i) : new Second(i);
            return (T)result;
        }
    }

    private sealed class Batch
    {
        // Reverse declaration order. A field index must never imply a stride.
        public readonly First X31, X30, X29, X28, X27, X26, X25, X24, X23, X22, X21, X20, X19, X18, X17, X16, X15, X14, X13, X12, X11, X10, X09, X08, X07, X06, X05, X04, X03, X02, X01, X00;
        public readonly Second Y64, Y63, Y62, Y61, Y60, Y59, Y58, Y57, Y56, Y55, Y54, Y53, Y52, Y51, Y50, Y49, Y48, Y47, Y46, Y45, Y44, Y43, Y42, Y41, Y40, Y39, Y38, Y37, Y36, Y35, Y34, Y33, Y32;

        public Batch(ISource source)
        {
            published = this;
#if ASSIGNMENT_RUN_EH
            try
            {
#endif
            X00 = source.Get<First>(new Key("L", "A"));
            X01 = source.Get<First>(new Key("L", "B"));
            X02 = source.Get<First>(new Key("L", "C"));
            X03 = source.Get<First>(new Key("L", "D"));
            X04 = source.Get<First>(new Key("L", "E"));
            X05 = source.Get<First>(new Key("L", "F"));
            X06 = source.Get<First>(new Key("L", "G"));
            X07 = source.Get<First>(new Key("L", "H"));
            X08 = source.Get<First>(new Key("L", "I"));
            X09 = source.Get<First>(new Key("L", "J"));
            X10 = source.Get<First>(new Key("L", "K"));
            X11 = source.Get<First>(new Key("L", "L"));
            X12 = source.Get<First>(new Key("L", "M"));
            X13 = source.Get<First>(new Key("L", "N"));
            X14 = source.Get<First>(new Key("L", "O"));
            X15 = source.Get<First>(new Key("L", "P"));
            X16 = source.Get<First>(new Key("L", "Q"));
            X17 = source.Get<First>(new Key("L", "R"));
            X18 = source.Get<First>(new Key("L", "S"));
            X19 = source.Get<First>(new Key("L", "T"));
            X20 = source.Get<First>(new Key("L", "U"));
            X21 = source.Get<First>(new Key("L", "V"));
            X22 = source.Get<First>(new Key("L", "W"));
            X23 = source.Get<First>(new Key("L", "X"));
            X24 = source.Get<First>(new Key("L", "Y"));
            X25 = source.Get<First>(new Key("L", "Z"));
            X26 = source.Get<First>(new Key("L", "a"));
            X27 = source.Get<First>(new Key("L", "b"));
            X28 = source.Get<First>(new Key("L", "c"));
            X29 = source.Get<First>(new Key("L", "d"));
            X30 = source.Get<First>(new Key("L", "e"));
            X31 = source.Get<First>(new Key("L", "k"));
            Y32 = source.Get<Second>(new Key("R", "m"));
            Y33 = source.Get<Second>(new Key("R", "n"));
            Y34 = source.Get<Second>(new Key("R", "p"));
            Y35 = source.Get<Second>(new Key("R", "q"));
            Y36 = source.Get<Second>(new Key("R", "r"));
            Y37 = source.Get<Second>(new Key("R", "s"));
            Y38 = source.Get<Second>(new Key("R", "t"));
            Y39 = source.Get<Second>(new Key("R", "u"));
            Y40 = source.Get<Second>(new Key("R", "v"));
            Y41 = source.Get<Second>(new Key("R", "w"));
            Y42 = source.Get<Second>(new Key("R", "x"));
            Y43 = source.Get<Second>(new Key("R", "y"));
            Y44 = source.Get<Second>(new Key("R", "z"));
            Y45 = source.Get<Second>(new Key("R", "0"));
            Y46 = source.Get<Second>(new Key("R", "1"));
            Y47 = source.Get<Second>(new Key("R", "2"));
            Y48 = source.Get<Second>(new Key("R", "3"));
            Y49 = source.Get<Second>(new Key("R", "4"));
            Y50 = source.Get<Second>(new Key("R", "5"));
            Y51 = source.Get<Second>(new Key("R", "6"));
            Y52 = source.Get<Second>(new Key("R", "7"));
            Y53 = source.Get<Second>(new Key("R", "8"));
            Y54 = source.Get<Second>(new Key("R", "9"));
            Y55 = source.Get<Second>(new Key("R", "A"));
            Y56 = source.Get<Second>(new Key("R", "B"));
            Y57 = source.Get<Second>(new Key("R", "C"));
            Y58 = source.Get<Second>(new Key("R", "D"));
            Y59 = source.Get<Second>(new Key("R", "E"));
            Y60 = source.Get<Second>(new Key("R", "F"));
            Y61 = source.Get<Second>(new Key("R", "F"));
            Y62 = source.Get<Second>(new Key("R", "G"));
            Y63 = source.Get<Second>(new Key("R", "H"));
            Y64 = source.Get<Second>(new Key("R", "I"));
#if ASSIGNMENT_RUN_EH
            }
            finally { exits++; }
#endif
        }

        public void CheckPrefix(int count)
        {
            var fields = new Item?[]
            {
                X00, X01, X02, X03, X04, X05, X06, X07, X08, X09, X10, X11, X12,
                X13, X14, X15, X16, X17, X18, X19, X20, X21, X22, X23, X24, X25,
                X26, X27, X28, X29, X30, X31, Y32, Y33, Y34, Y35, Y36, Y37, Y38,
                Y39, Y40, Y41, Y42, Y43, Y44, Y45, Y46, Y47, Y48, Y49, Y50, Y51,
                Y52, Y53, Y54, Y55, Y56, Y57, Y58, Y59, Y60, Y61, Y62, Y63, Y64,
            };
            for (int i = 0; i < fields.Length; i++)
            {
                if (i < count)
                {
                    if (fields[i] is not Item item || item.Index != i)
                        throw new InvalidOperationException("Missing or reordered write");
                }
                else if (fields[i] is not null)
                    throw new InvalidOperationException("Field written before its turn");
            }
        }
    }

    private static void Run(int failureAt, bool failInConstructor)
    {
        published = null;
        stop = failureAt;
        stopInKey = failInConstructor;
        keys = 0;
#if ASSIGNMENT_RUN_EH
        exits = 0;
#endif
        var source = new Source();
        bool interrupted = false;
        try { _ = new Batch(source); }
        catch (Interrupted) { interrupted = true; }
        int completed = failureAt < 0 ? Expected.Length : failureAt;
        if (interrupted != (failureAt >= 0) || keys != completed + (interrupted ? 1 : 0)
            || source.Calls != completed + (interrupted && !stopInKey ? 1 : 0))
            throw new InvalidOperationException("Incorrect exception boundary");
#if ASSIGNMENT_RUN_EH
        if (exits != 1) throw new InvalidOperationException("Lost finally");
#endif
        GC.Collect();
        published!.CheckPrefix(completed);
    }

    public static void Verify()
    {
        Run(-1, false);
        foreach (int offset in new[] { 0, 1, 17, 31, 32, 33, 53, 64 })
        {
            Run(offset, false);
            Run(offset, true);
        }
        keys = 0;
        stop = -1;
        published = null;
        try
        {
            _ = new Batch(null!);
            throw new InvalidOperationException("Missing callvirt null check");
        }
        catch (NullReferenceException)
        {
            if (keys != 1) throw new InvalidOperationException("Receiver checked before constructing the key");
            published!.CheckPrefix(0);
        }
    }
}
