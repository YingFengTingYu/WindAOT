using System.Runtime.InteropServices.ObjectiveC;
using Foundation;

// Keep the resource, registrar and collector checks in ordinary SDK code so
// the same projects can also be built with Apple's .NET workload directly.
internal sealed class Palette
{
    private readonly string[] names;
    internal int Index { get; private set; } = -1;

    internal Palette(NSObject owner)
    {
        var resource = NSBundle.MainBundle.PathForResource("Palette", "txt");
        names = File.ReadAllLines(resource ?? throw new InvalidOperationException("Missing palette resource."));
        var handle = ObjectiveCMarshal.CreateReferenceTrackingHandle(owner, out var memory);
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var again = ObjectiveCMarshal.GetOrCreateReferenceTrackingMemory(owner);
            if (memory.IsEmpty || memory != again || !ReferenceEquals(handle.Target, owner))
                throw new InvalidOperationException("Lost Objective-C peer or tracking memory.");
        }
        finally { handle.Free(); }
    }

    internal string Advance()
    {
        Index = (Index + 1) % names.Length;
        string name = names[Index];
        Console.WriteLine("Palette selected " + name);
        return name;
    }
}
