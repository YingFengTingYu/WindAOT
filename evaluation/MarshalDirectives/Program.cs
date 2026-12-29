using System;
using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Auto)]
    private struct AutoFlag { public bool Enabled; public byte Tag; }

    [StructLayout(LayoutKind.Auto, CharSet = CharSet.Auto)]
    private struct AutoChar { public char Value; }

    [DllImport("unreachable_marshalling_probe")]
    private static extern int FlagRef(ref AutoFlag flag);

    [DllImport("unreachable_marshalling_probe")]
    private static extern int CharRef(ref AutoChar value);

    private static void Reject(string label, Action invoke)
    {
        try { invoke(); }
        catch (MarshalDirectiveException ex)
        {
            if (ex.GetType() != typeof(MarshalDirectiveException)
                || ex.HResult != unchecked((int)0x80131535) || string.IsNullOrEmpty(ex.Message))
                throw;
            Console.WriteLine(label + " " + ex.HResult.ToString("X8"));
            return;
        }
        throw new Exception(label + " unexpectedly entered native code");
    }

    private static void Main()
    {
        // This assembly permits marshalling, but the dependency declaring each
        // import opts out. Exercise both direct calls and address-taken imports.
        var word = new Imports.Word { Value = 7 };
        var flag = new Imports.Flag { Enabled = true, Tag = 4 };
        Reject("disabled ref", () => Imports.BlittableRef(ref word));
        Reject("disabled array", () => Imports.BlittableArray(new[] { word }));
        Reject("disabled bool ref", () => Imports.FlagRef(ref flag));
        Func<Imports.Flag[], int> indirect = Imports.FlagArray;
        Reject("disabled bool array", () => indirect(new[] { flag }));
        var autoFlag = new AutoFlag { Enabled = true, Tag = 2 };
        var autoChar = new AutoChar { Value = 'A' };
        Reject("auto bool ref", () => FlagRef(ref autoFlag));
        Reject("auto char ref", () => CharRef(ref autoChar));
        if (!Imports.Scalar()) throw new Exception("valid primitive call failed");
        Console.WriteLine("disabled scalar OK");
    }
}
