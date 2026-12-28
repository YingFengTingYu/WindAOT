using System.Globalization;

namespace Dn2Cpp;

/// <summary>Runs one managed trimming operation using an invocation-local assembly graph.</summary>
public static class DietRunner
{
    /// <summary>
    /// Publishes the selected generation and returns its typed manifest.
    /// An optional result path receives the same v2 manifest as the output pointer.
    /// Diagnostic writers belong to the caller and default to silent sinks.
    /// </summary>
    public static DietResult Run(DietRequest request, string? resultPath = null,
        TextWriter? log = null, TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            // The standalone CLI has always used invariant formatting for stable
            // descriptors and hashes. Only this synchronous call adopts that policy.
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            using var operation = new AssemblyDiet(request.Snapshot(), log ?? TextWriter.Null,
                error ?? TextWriter.Null);
            return operation.Run(resultPath);
        }
        finally
        {
            CultureInfo.CurrentUICulture = uiCulture;
            CultureInfo.CurrentCulture = culture;
        }
    }
}
