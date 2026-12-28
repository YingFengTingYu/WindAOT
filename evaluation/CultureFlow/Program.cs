using System.Globalization;

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name + " " + CultureInfo.CurrentCulture.Name + " / " + CultureInfo.CurrentUICulture.Name);
    }

    static void Pair(string culture, string ui)
    {
        var current = Thread.CurrentThread;
        Check(current.CurrentCulture.Name == culture && current.CurrentUICulture.Name == ui
            && ReferenceEquals(current.CurrentCulture, CultureInfo.CurrentCulture)
            && ReferenceEquals(current.CurrentUICulture, CultureInfo.CurrentUICulture), "culture pair");
    }

    static async Task Flow(Task release)
    {
        Pair("fr-FR", "en-US");
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        Thread.CurrentThread.CurrentUICulture = new CultureInfo("fr-FR");
        await release.ConfigureAwait(false);
        await Task.Yield();
        Pair("de-DE", "fr-FR");
    }

    static void Foreign(Thread other)
    {
        try { _ = other.CurrentCulture; throw new Exception("foreign read"); }
        catch (InvalidOperationException) { }
        try { other.CurrentUICulture = CultureInfo.InvariantCulture; throw new Exception("foreign write"); }
        catch (InvalidOperationException) { }
    }

    static void Main()
    {
        Thread.CurrentThread.CurrentCulture = new CultureInfo("fr-FR");
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        Pair("fr-FR", "en-US");
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flow = Flow(source.Task);
        Pair("fr-FR", "en-US");
        Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");
        source.SetResult();
        flow.GetAwaiter().GetResult();
        Pair("en-US", "en-US");
        Console.WriteLine("Async cultures passed");

        var main = Thread.CurrentThread;
        bool checkedThread = false;
        var thread = new Thread(() =>
        {
            Pair("de-DE", "fr-FR");
            Foreign(main);
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Pair("", "fr-FR");
            checkedThread = true;
        });
        thread.CurrentCulture = new CultureInfo("de-DE");
        thread.CurrentUICulture = new CultureInfo("fr-FR");
        thread.Start();
        Check(thread.Join(5000) && checkedThread, "thread completion");
        Foreign(thread);
        Pair("en-US", "en-US");
        Console.WriteLine("Pre-start cultures passed");

        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        using (ExecutionContext.SuppressFlow()) Task.Run(() => Pair("", "")).GetAwaiter().GetResult();
        Task.Run(() => Pair("en-US", "en-US")).GetAwaiter().GetResult();
        Check(CultureInfo.CurrentCulture.Name == "en-US", "parent");
        try { Thread.CurrentThread.CurrentCulture = null!; throw new Exception("null accepted"); }
        catch (ArgumentNullException e) { Check(e.ParamName == "value", "argument name"); }
        Console.WriteLine("Culture defaults passed");
    }
}
