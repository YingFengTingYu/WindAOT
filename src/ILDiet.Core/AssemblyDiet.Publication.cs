namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    // CleanupOutputs removes old generations and staging directories. Writers
    // in this process must not clean another invocation's pending generation.
    // Only publication shares a gate. No graph or request survives in this map.
    private sealed class PublicationGate
    {
        internal int Users;
    }

    private static readonly Dictionary<string, PublicationGate> s_publications = new(PathComparer);

    private DietResult PublishOutputs(string? resultPath)
    {
        string path = PhysicalPath(_request.Output);
        PublicationGate gate;
        lock (s_publications)
        {
            if (!s_publications.TryGetValue(path, out var current))
                s_publications.Add(path, current = new PublicationGate());
            gate = current;
            // Count waiters as well so the gate cannot be replaced under them.
            gate.Users++;
        }

        try
        {
            lock (gate)
                return WriteOutputs(resultPath);
        }
        finally
        {
            lock (s_publications)
            {
                if (--gate.Users == 0)
                    s_publications.Remove(path);
            }
        }
    }
}
