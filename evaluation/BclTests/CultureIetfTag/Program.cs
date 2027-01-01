using System.Globalization;
foreach (string? name in new string?[] {"", "en-US", "fr-FR", "zh-Hans", "zh-Hant", "zh-CHS", "zh-CHT", "es-ES_tradnl", "de-DE_phoneb", null})
{
    try
    {
        var c = CultureInfo.GetCultureInfoByIetfLanguageTag(name!);
        Console.WriteLine($"{name ?? "<null>"}: {c.Name}/{c.LCID}/{c.IsReadOnly}");
    }
    catch (ArgumentException ex)
    {
        Console.WriteLine($"{name ?? "<null>"}: {ex.GetType().Name}/{ex.ParamName}");
    }
}
