// No Console, assertions, culture constructors or direct formatter calls.
static class Program
{
    static int Main()
    {
        var provider = new Probe();
        object? value = Convert.ChangeType(new DateTime(2024, 2, 29, 17, 6, 7), typeof(string), provider);
        if (value is not string) return 2;
        return provider.Calls == 1 ? 0 : 1;
    }

    sealed class Probe : IFormatProvider
    {
        public int Calls;

        public object? GetFormat(Type? type)
        {
            ++Calls;
            return null;
        }
    }
}
