using System;

// Independent entry points in the original assembly. A successful void Run
// returns normally. A missing type, missing method or test failure escapes.
static class Program
{
    static void Main(string[] args)
    {
        if (args.Length != 1)
            throw new ArgumentException("Expected bcl, bounds, nan or division.");
        switch (args[0])
        {
            case "bcl":
                Type.GetType("TestPreinitializedBclTypes, Preinitialization", true).GetMethod("Run").Invoke(null, null);
                break;
            case "bounds":
                Type.GetType("TestArrayLoadBounds, Preinitialization", true).GetMethod("Run").Invoke(null, null);
                break;
            case "nan":
                Type.GetType("TestFloatNaNComparison, Preinitialization", true).GetMethod("Run").Invoke(null, null);
                break;
            case "division":
                Type.GetType("TestDivisionOverflow, Preinitialization", true).GetMethod("Run").Invoke(null, null);
                break;
            default:
                throw new ArgumentException("Expected bcl, bounds, nan or division.");
        }
    }
}
