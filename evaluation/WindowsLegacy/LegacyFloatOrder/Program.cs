// Test both the value-producing and branch forms of the unordered IL
// comparisons. Keep the ordered predicates together to exercise v141 CSE.
static class Program
{
    static bool less, greater, atMost, atLeast;

    static int Compare(double x, double y)
    {
        less = x < y;
        greater = x > y;
        atMost = x <= y;
        atLeast = x >= y;
        if (x <= y) return x >= y ? 0 : -1;
        if (x >= y) return 1;
        return 2;
    }

    static int Compare(float x, float y)
    {
        less = x < y;
        greater = x > y;
        atMost = x <= y;
        atLeast = x >= y;
        if (x <= y) return x >= y ? 0 : -1;
        if (x >= y) return 1;
        return 2;
    }

    static void Check(int expected, int actual)
    {
        if (actual != expected || less != (expected == -1) || greater != (expected == 1) ||
            atMost != (expected is -1 or 0) || atLeast != (expected is 0 or 1))
            throw new InvalidOperationException("Floating-point order");
    }

    static void Pair(float x, float y, int expected)
    {
        Check(expected, Compare(x, y));
        Check(expected, Compare((double)x, y));
    }

    static void Main()
    {
        Pair(float.NaN, 0, 2);
        Pair(0, float.NaN, 2);
        Pair(float.NaN, float.NaN, 2);
        Pair(-0.0f, 0.0f, 0);
        Pair(-1, 1, -1);
        Pair(1, -1, 1);
        Pair(float.PositiveInfinity, float.PositiveInfinity, 0);
        Pair(float.NegativeInfinity, float.PositiveInfinity, -1);
        Pair(float.PositiveInfinity, float.NegativeInfinity, 1);
        Console.WriteLine("Single and Double comparisons passed");
    }
}
