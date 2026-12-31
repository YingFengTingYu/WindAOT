using System;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static RuntimeTypeHandle Handle() => typeof(UnknownMethods).TypeHandle;

    static unsafe int Main(string[] args)
    {
        if (args.Length != 1) return 31;
        switch (args[0])
        {
            case "start": return 100;
            case "field": return UnknownMethods.Values.Query != null ? 100 : 32;
            case "copy": return CopiedUnknown.Values.Release != null ? 100 : 33;
            case "method": return UnknownMethods.Enter();
            case "reflection":
                var value = (UnknownTable)typeof(UnknownMethods).GetField("Values").GetValue(null);
                return value.Add != null ? 100 : 34;
            case "direct":
                RuntimeHelpers.RunClassConstructor(typeof(UnknownMethods).TypeHandle);
                return 100;
            case "handle":
                RuntimeHelpers.RunClassConstructor(Handle());
                return 100;
            default: return 35;
        }
    }
}
