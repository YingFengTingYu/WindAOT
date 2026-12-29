namespace ParameterSource;

public static class Counts
{
    public static int Local, Hidden, Metadata;
    public static bool Throw;
}

public abstract class GroupAttribute(string key) : Attribute { public string Key => key; }
public sealed class VisibleAttribute() : GroupAttribute("visible");

[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class LocalOnlyAttribute : GroupAttribute
{
    public LocalOnlyAttribute() : base("local") => Counts.Local++;
}

public sealed class ShadowAttribute(string key) : Attribute
{
    public string Key => key;
    public ShadowAttribute(int value) : this("hidden") => Counts.Hidden++;
}

public sealed class MetadataOnlyAttribute : Attribute
{
    public MetadataOnlyAttribute()
    {
        Counts.Metadata++;
        if (Counts.Throw) throw new InvalidOperationException("unexpected construction");
    }
}

public class Base<T>
{
    public virtual void Run([Visible, LocalOnly, Shadow(1), MetadataOnly] T value) { }
}
