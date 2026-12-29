using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
bool verbatim = args is ["--messages"];

void Probe(string tag, Exception error, bool generated = false)
{
    string? file = error switch
    {
        FileLoadException ex => ex.FileName,
        FileNotFoundException ex => ex.FileName,
        BadImageFormatException ex => ex.FileName,
        _ => throw new InvalidOperationException(tag)
    };
    string? message = error.Message;
    if (!ReferenceEquals(message, error.Message))
        throw new InvalidOperationException(tag + " message was not cached");
    if (generated && (string.IsNullOrEmpty(message)
        || (file is not null && !message.Contains(file, StringComparison.Ordinal))))
        throw new InvalidOperationException(tag + " missing load diagnostic");

    // CoreCLR includes OS/HRESULT descriptions. The native pass compares the
    // exact generated text against NativeAOT, including the null/empty distinction.
    string text = generated && !verbatim ? "<generated>" : message ?? "<null>";
    Console.WriteLine($"{tag} {error.HResult:X8} {file ?? "<null>"} {error.InnerException?.Message} {text}");
}

const string name = "folder/文档{0}.dll";
var inner = new Exception("inner");
Probe("load", new FileLoadException());
Probe("load-null", new FileLoadException(null), true);
Probe("load-empty-file", new FileLoadException(null, ""), true);
Probe("load-file", new FileLoadException(null, name), true);
Probe("load-inner", new FileLoadException(null, name, inner), true);
Probe("load-empty", new FileLoadException("", name));
Probe("load-custom", new FileLoadException("explicit", name, inner));
Probe("missing", new FileNotFoundException());
Probe("missing-null", new FileNotFoundException(null));
Probe("missing-file", new FileNotFoundException(null, name), true);
Probe("missing-empty", new FileNotFoundException("", name));
Probe("missing-custom", new FileNotFoundException("explicit", name, inner));
Probe("image", new BadImageFormatException());
Probe("image-file", new BadImageFormatException(null, name), true);
Probe("image-custom", new BadImageFormatException("explicit", name, inner));

TypeLookup.Run(verbatim);
TypeLoadRestore.Run(verbatim);

if (System.SR.Arg_TypeLoadException != "application resource"
    || new TypeLoadException(null).Message == System.SR.Arg_TypeLoadException)
    throw new InvalidOperationException("Resource getter resolved in the wrong assembly");

// Libraries can each carry an internal SR, including an identically named getter.
namespace System
{
    internal static class SR
    {
        internal static string Arg_TypeLoadException => "application resource";
    }
}
