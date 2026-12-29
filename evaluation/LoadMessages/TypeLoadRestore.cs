using System.Collections;
using System.Runtime.Serialization;

// Exercise the protected legacy constructor with local, in-memory values only.
#pragma warning disable SYSLIB0050, SYSLIB0051
internal sealed class TypeLoadRestore : TypeLoadException
{
    private TypeLoadRestore(SerializationInfo info) : base(info, default) { }

    internal static void Run(bool verbatim)
    {
        Restore("type-restore-default", null, null, verbatim);
        Restore("type-restore-named", "Missing.文{0}", null, verbatim);
        Restore("type-restore-empty", "Missing.文{0}", "", verbatim);
        Restore("type-restore-custom", "Missing.文{0}", "explicit {0} 文", verbatim);
    }

    private static void Restore(string tag, string? type, string? message, bool verbatim)
    {
        var inner = new Exception("inner");
        inner.Data["key"] = "value";
        var info = new SerializationInfo(typeof(TypeLoadException), new FormatterConverter());
        info.AddValue("Message", message, typeof(string));
        info.AddValue("InnerException", inner, typeof(Exception));
        info.AddValue("Data", inner.Data, typeof(IDictionary));
        info.AddValue("HelpURL", "help");
        info.AddValue("HResult", new TypeLoadException().HResult);
        info.AddValue("Source", "source");
        info.AddValue("StackTraceString", "local 文");
        info.AddValue("RemoteStackTraceString", "remote ");
        info.AddValue("TypeLoadClassName", type, typeof(string));
        info.AddValue("TypeLoadAssemblyName", "Example");
        info.AddValue("TypeLoadMessageArg", "extra");
        info.AddValue("TypeLoadResourceID", 0);

        var error = new TypeLoadRestore(info);
        GC.Collect();
        string text = error.Message;
        if (!ReferenceEquals(error.InnerException, inner) || error.TypeName != (type ?? "")
            || error.HResult != new TypeLoadException().HResult || error.HelpLink != "help"
            || error.Source != "source" || !ReferenceEquals(error.Data, inner.Data)
            || error.StackTrace != "remote local 文" || !ReferenceEquals(text, error.Message)
            || (message == null ? string.IsNullOrEmpty(text) : text != message))
            throw new InvalidOperationException(tag + " lost exception state");

        var output = new SerializationInfo(typeof(TypeLoadException), new FormatterConverter());
        ((Exception)error).GetObjectData(output, default);
        if (output.GetString("StackTraceString") != "local 文"
            || output.GetString("RemoteStackTraceString") != "remote "
            || output.GetString("TypeLoadClassName") != type || output.GetString("Message") != text)
            throw new InvalidOperationException(tag + " failed to round-trip");

        // CoreCLR alone substitutes a type and assembly for a missing message.
        if (!verbatim && message == null) text = "<generated>";
        Console.WriteLine($"{tag} {error.HResult:X8} {error.TypeName} {text}");
    }
}
#pragma warning restore SYSLIB0050, SYSLIB0051
