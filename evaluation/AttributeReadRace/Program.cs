using System.Reflection;
using System.Threading;

sealed class CountAttribute : Attribute
{
    public CountAttribute(int id) => throw new Exception("Attribute was constructed");
    public int Number { get => -1; set => throw new Exception("Setter executed"); }
    public string? Name;
}

[Count(123, Number = 456, Name = "sample")]
sealed class Tagged { }

static class Program
{
    static void Main()
    {
        for (int trial = 0; trial != 12; trial++)
        {
            CustomAttributeData data = typeof(Tagged).GetCustomAttributesData()
                .Single(x => x.AttributeType == typeof(CountAttribute));
            using var start = new ManualResetEvent(false);
            var workers = new Thread[4];
            var constructors = new IList<CustomAttributeTypedArgument>[workers.Length];
            var names = new IList<CustomAttributeNamedArgument>[workers.Length];
            for (int i = 0; i < workers.Length; i++)
            {
                int index = i;
                workers[i] = new Thread(() =>
                {
                    start.WaitOne();
                    if (index % 2 == 0)
                    {
                        names[index] = data.NamedArguments;
                        constructors[index] = data.ConstructorArguments;
                    }
                    else
                    {
                        constructors[index] = data.ConstructorArguments;
                        names[index] = data.NamedArguments;
                    }
                });
                workers[i].Start();
            }
            start.Set();
            foreach (Thread thread in workers)
                if (!thread.Join(10000)) throw new Exception("Worker failed to complete");
            GC.Collect();
            // CLR may issue multiple equivalent lists to simultaneous first callers.
            // Once initialized, both current lists must stay stable.
            var fixedList = data.ConstructorArguments;
            var namedList = data.NamedArguments;
            if (!ReferenceEquals(fixedList, data.ConstructorArguments) ||
                !ReferenceEquals(namedList, data.NamedArguments))
                throw new Exception("Published lists changed");
            for (int i = 0; i < workers.Length; i++)
            {
                if ((int)constructors[i][0].Value! != 123 || names[i].Count != 2 ||
                    !names[i][0].IsField || names[i][1].IsField ||
                    (string)names[i][0].TypedValue.Value! != "sample" ||
                    (int)names[i][1].TypedValue.Value! != 456)
                    throw new Exception("Missing value");
            }
        }
        Console.WriteLine("parallel attribute metadata ok");
    }
}
