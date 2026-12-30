using System.Reflection;

static class Program
{
#if RESOURCE_KEYS
    static readonly bool Keys = true;
#else
    static readonly bool Keys = false;
#endif

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Message(Exception error, string key)
    {
        string actual = error.Message;
        Console.WriteLine(actual);
        Check((actual == key) == Keys && actual.Length > 0, key.Split(',')[0]);
    }

    static int Main()
    {
        Check(AppContext.TryGetSwitch("System.Resources.UseSystemResourceKeys", out bool flag) && flag == Keys,
            "target switch");
        Message(new OverflowException(), "Arg_OverflowException");
        Message(new InvalidOperationException(), "Arg_InvalidOperationException");
        Message(new TypeLoadException(), "Arg_TypeLoadException");
        Message(new FileLoadException(null, "sample.dll"), "IO_FileLoad_FileName, sample.dll");
        Message(new ArgumentException("explicit", "name"), "explicit Arg_ParamName_Name, name");
        try { ArgumentNullException.ThrowIfNull((object?)null, "input"); throw new Exception("missing null check"); }
        catch (ArgumentNullException e) { Message(e, "ArgumentNull_Generic Arg_ParamName_Name, input"); }
        try { ArgumentOutOfRangeException.ThrowIfNegative(-3, "number"); throw new Exception("missing range check"); }
        catch (ArgumentOutOfRangeException e)
        {
            Message(e, "ArgumentOutOfRange_Generic_MustBeNonNegative, number, -3 Arg_ParamName_Name, number"
                + Environment.NewLine + "ArgumentOutOfRange_ActualValue, -3");
        }
        Check(new InvalidOperationException("custom").Message == "custom", "user text");
        if (Keys)
        {
            Check(typeof(object).Assembly.GetManifestResourceNames().Length == 0, "CoreLib resources");
            Check(typeof(Console).Assembly.GetManifestResourceNames().Length == 0, "Console resources");
        }
        var assembly = Assembly.GetExecutingAssembly();
        string[] names = assembly.GetManifestResourceNames();
        Check(names.Length == 1 && names[0] == "FxResources.Custom.SR.resources", "application manifest");
        using var stream = assembly.GetManifestResourceStream(names[0]);
        Check(stream != null && stream.ReadByte() == 'a', "application data");
        return 100;
    }
}
