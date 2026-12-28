using System.Globalization;

namespace Dn2Cpp;

internal static class Program
{
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
            {
                Console.WriteLine("Usage: ildiet <assembly.dll> [-r <reference.dll>] --link-xml <file> [-o <directory>] [--project-root <directory>] [--link-feature <com|sre|remoting>] [--work-budget <n>] [--ildiet-skip-assembly <name>] [--stripping-level high|medium|low]");
                Console.WriteLine("       ildiet --request <request.xml> --result <result.xml> [--work-budget <n>] [--no-output-path]");
                Console.WriteLine("       Either mode accepts --token-map <new.tsv> outside the managed output directory.");
                return args.Length == 0 ? 1 : 0;
            }
            var request = ParseCommandLine(args, out string? resultPath);
            DietRunner.Run(request, resultPath, Console.Out, Console.Error);
            return 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine("ILDiet: error: " + exception.Message);
            return 1;
        }
    }

    private static DietRequest ParseCommandLine(string[] args, out string? resultPath)
    {
        var request = new DietRequest { IsDirectCommandLine = true };
        string? requestPath = null;
        resultPath = null;
        string? directInputOption = null;
        for (int i = 0; i < args.Length; i++)
        {
            string Value()
            {
                if (++i == args.Length) throw new NotSupportedException("missing value for " + args[i - 1]);
                return args[i];
            }
            if (request.TryApplyArgument(args, ref i))
                continue;
            string argument = args[i];
            switch (argument)
            {
                case "--request":
                    if (requestPath is not null)
                        throw new NotSupportedException("--request may only be specified once");
                    requestPath = Value();
                    break;
                case "--result":
                    if (resultPath is not null)
                        throw new NotSupportedException("--result may only be specified once");
                    resultPath = Value();
                    break;
                case "-o": request.Output = Value(); break;
                case "-r": request.References.Add(Value()); break;
                case "--link-xml": request.LinkXml.Add(Value()); break;
                case "--project-root": request.ProjectRoots.Add(Value()); break;
                case "--link-feature": request.Features.Add(Value()); break;
                case "--ildiet-skip-assembly": request.SkipAssemblies.Add(Value()); break;
                case "--stripping-level": request.StrippingLevel = DietRequest.ParseStrippingLevel(Value()); break;
                default:
                    if (args[i].StartsWith('-') || request.Input.Length != 0)
                        throw new NotSupportedException("unknown argument: " + args[i]);
                    request.Input = args[i];
                    break;
            }
            if (argument is not ("--request" or "--result"))
                directInputOption ??= argument;
        }
        if (requestPath is not null)
        {
            if (directInputOption is not null)
                throw DietRequest.DirectInputError(directInputOption);
            var fromFile = DietRequest.Read(requestPath);
            fromFile.WorkBudget = request.WorkBudget ?? fromFile.WorkBudget;
            fromFile.TokenMap = request.TokenMap;
            fromFile.ShowOutputPath = request.ShowOutputPath;
            return fromFile;
        }
        if (request.Input.Length == 0) throw new NotSupportedException("an input assembly is required");
        return request;
    }
}
