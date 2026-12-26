namespace WindAOT.Managed;

internal static class TextSequences<T>
{
    public static string Join(string separator, IEnumerable<T> source)
    {
        var builder = new System.Text.StringBuilder();
        bool first = true;
        foreach (var item in source)
        {
            if (!first) builder.Append(separator);
            if (item is not null) builder.Append(item.ToString());
            first = false;
        }
        return builder.ToString();
    }
}
