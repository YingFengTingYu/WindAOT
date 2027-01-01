// The fixed-work host runs the original methods directly. Only discovery
// annotations and the random input provider are supplied locally. No BDN
// measurement infrastructure is compiled into the application under test.
namespace BenchmarkDotNet.Attributes
{
    internal sealed class BenchmarkAttribute : Attribute
    {
        public string Description { get; set; }
        public int OperationsPerInvoke { get; set; }
    }
    internal sealed class GlobalSetupAttribute : Attribute
    {
        public string Target { get; set; }
        public string[] Targets { get; set; }
    }
    internal sealed class BenchmarkCategoryAttribute : Attribute
    {
        public BenchmarkCategoryAttribute(params string[] values) { }
    }
    internal sealed class MemoryDiagnoserAttribute : Attribute
    {
        public MemoryDiagnoserAttribute(bool enabled) { }
    }
    internal sealed class MemoryRandomizationAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    internal sealed class GenericTypeArgumentsAttribute : Attribute
    {
        public GenericTypeArgumentsAttribute(Type type) { }
    }
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    internal sealed class ArgumentsAttribute : Attribute
    {
        public ArgumentsAttribute(int n) { }
    }
    internal sealed class ArgumentsSourceAttribute : Attribute
    {
        public ArgumentsSourceAttribute(string method) { }
    }
}

namespace BenchmarkDotNet.Extensions
{
    internal static class ValuesGenerator
    {
        // Identical random inputs for both dispatch tests on every runtime.
        public static T[] Array<T>(int n)
        {
            var rng = new Random(42);
            var values = new double[n];
            for (int i = 0; i < n; i++) values[i] = rng.NextDouble();
            return (T[])(object)values;
        }
    }
}
