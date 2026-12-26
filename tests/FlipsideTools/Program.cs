using Flipside.Game;

// Link the original tools without the ASP.NET server. The individual entry
// points allow a focused --check or native build without the other tools.
internal static class ToolChecks
{
    internal static int Main(string[] args)
    {
        if (args.Length == 0) return 2;
        string[] options = args[1..];
        switch (args[0])
        {
            case "perf": Perf(options); break;
            case "atlas": Atlas(options); break;
            case "flash-samples": Samples(options); break;
            case "course-replays": Courses(options); break;
            default: return 2;
        }
        return 0;
    }

    internal static void Perf(string[] args)
    {
        TrackContent.LoadInstalled();
        PerformanceChecks.Run(args);
    }

    internal static void Atlas(string[] args) => AtlasChecks.Run(args);

    internal static void Samples(string[] args)
    {
        TrackContent.LoadInstalled();
        FlashSamples.Run(args);
    }

    internal static void Courses(string[] args)
    {
        TrackContent.LoadInstalled();
        CourseReplayChecks.Run(args);
    }
}
