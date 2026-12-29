using System.ComponentModel;
using System.Runtime.CompilerServices;

static class TaskResults
{
    // No producer ever constructs the result interfaces. A consumer still has
    // to compile its result casts and preserve the exceptions on each path.
    interface IProvider
    {
        Task<ISupportInitialize?> Initialize();
        ValueTask<IEditableObject?> Edit();
        Task<IChangeTracking?> Track();
    }

    sealed class Unavailable : IProvider
    {
        public Task<ISupportInitialize?> Initialize() => throw new NotSupportedException("initialize");
        public ValueTask<IEditableObject?> Edit() => throw new NotSupportedException("edit");
        public Task<IChangeTracking?> Track() => throw new NotSupportedException("track");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<bool> Read(IProvider provider, int index)
    {
        if (index == 0) return await provider.Initialize() is ISupportInitializeNotification;
        if (index == 1) return await provider.Edit().ConfigureAwait(false) != null;
        return provider.Track().Result != null;
    }

    public static void Run()
    {
        var provider = new Unavailable();
        string[] operations = ["initialize", "edit", "track"];
        for (int i = 0; i < operations.Length; i++)
        {
            try
            {
                Read(provider, i).GetAwaiter().GetResult();
                throw new Exception("Expected provider failure");
            }
            catch (NotSupportedException ex) when (ex.Message == operations[i]) { }
        }
        Console.WriteLine("task result interfaces ok");
    }
}
