using System.ComponentModel;
using System.Reflection;

[assembly: AssemblyMetadata("first", "north")]
[assembly: AssemblyMetadata("second", "south")]

namespace CatalogLibrary;

public static class Catalog
{
    // Neither this assembly nor its caller names these attribute types via typeof.
    public static readonly string Version = typeof(Catalog).Assembly.GetName().Version!.ToString(3);
    public static readonly string Title = typeof(Catalog).Assembly.GetCustomAttribute<AssemblyTitleAttribute>()!.Title;
    public static readonly string Build =
        typeof(Catalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    [Description("action")]
    public static void Run() { }
}
