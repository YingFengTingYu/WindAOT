using System.Text;
using System.Xml.Linq;

namespace WindAOT;

// Import the validated SDK launcher into an otherwise empty app/src/main.
// The managed callback chooses the original layout ID at run time.
internal static class AndroidActivityHost
{
    internal static void Write(AndroidActivityInput input, string templateRoot, string projectRoot, string cryptoLoad)
    {
        CheckPath(projectRoot);
        var main = Folder(Folder(Folder(projectRoot, "app"), "src"), "main");
        if (Directory.EnumerateFileSystemEntries(main).Any())
            throw new IOException("The Activity host requires an empty app/src/main.");

        var manifest = new XElement(input.Manifest);
        XNamespace android = "http://schemas.android.com/apk/res/android";
        manifest.Attribute("package")!.Remove();
        manifest.Element("uses-sdk")!.Remove();
        var application = manifest.Element("application")!;
        application.Attribute(android + "debuggable")?.Remove();
        application.Attribute(android + "extractNativeLibs")?.Remove();
        application.Elements("provider").Where(p =>
            (string?)p.Attribute(android + "name") == "mono.MonoRuntimeProvider").Remove();
        // AGP also reads the manifest through a character stream to infer
        // versionCode and versionName. A BOM reaches that parser as U+FEFF.
        using (var file = Create(main, "AndroidManifest.xml"))
        using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            manifest.Save(writer);

        CheckPath(input.ResourceDirectory);
        var res = Folder(main, "res");
        foreach (string dir in Directory.EnumerateDirectories(input.ResourceDirectory))
        {
            CheckPath(dir);
            string destination = Folder(res, Path.GetFileName(dir));
            foreach (string source in Directory.EnumerateFiles(dir))
            {
                CheckPath(source);
                using var original = File.OpenRead(source);
                using var copy = Create(destination, Path.GetFileName(source));
                original.CopyTo(copy);
            }
        }

        string Template(string name) => File.ReadAllText(Path.Combine(templateRoot, "activity", name));
        var java = Folder(main, "java");
        int separator = input.JavaClass.LastIndexOf('.');
        string package = input.JavaClass[..separator];
        string activity = input.JavaClass[(separator + 1)..];
        var lifecycle = new StringBuilder();
        string destroy = "super.onDestroy();";
        foreach (var item in input.Lifecycle)
        {
            string dispatch = $"org.windaot.host.ActivityBridge.lifecycle(this, {item.Code});";
            if (item.JavaName == "onDestroy")
            {
                destroy = dispatch;
                continue;
            }
            lifecycle.AppendLine("    @android.annotation.SuppressLint(\"MissingSuperCall\")")
                .AppendLine("    @Override")
                .AppendLine($"    protected void {item.JavaName}() {{")
                .AppendLine($"        {dispatch}")
                .AppendLine("    }")
                .AppendLine();
        }
        WriteJava(java, package, activity, Template("Activity.java")
            .Replace("@PACKAGE@", package).Replace("@ACTIVITY@", activity)
            .Replace("@LIFECYCLE@", lifecycle.ToString()).Replace("@DESTROY@", destroy));

        // AGP can reassign IDs and generate non-final R fields. Only the old
        // SDK constants are switch labels. Look up the linked fields by name.
        var cases = new StringBuilder();
        foreach (var (id, name) in input.Layouts.OrderBy(p => p.Key))
            cases.Append($"            case 0x{id:x8}: activity.setContentView(R.layout.{name}); return;\n");
        WriteJava(java, "org.windaot.host", "ActivityBridge",
            Template("ActivityBridge.java").Replace("@CRYPTO_LOAD@", cryptoLoad)
                .Replace("@LAYOUT_CASES@", cases.ToString().TrimEnd()));
    }

    private static void WriteJava(string root, string package, string name, string source)
    {
        foreach (string part in package.Split('.'))
            root = Folder(root, part);
        using var file = Create(root, name + ".java");
        using var writer = new StreamWriter(file);
        writer.Write(source);
    }

    private static void CheckPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot use a link in the Activity host: {path}");
    }

    private static string Child(string root, string name)
    {
        if (name is "" or "." or ".." || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new InvalidDataException($"Invalid Android host path component: {name}");
        return Path.Combine(root, name);
    }

    private static string Folder(string root, string name)
    {
        string path = Child(root, name);
        Directory.CreateDirectory(path);
        CheckPath(path);
        return path;
    }

    private static FileStream Create(string root, string name) =>
        new(Child(root, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
}
