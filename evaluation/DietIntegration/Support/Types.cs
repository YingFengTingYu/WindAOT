namespace Fixtures;

public sealed class Box<T>(T value)
{
    public T Value { get; } = value;
}

public static class Transform
{
    public static int Add(int value) => value + 2;
    public static int NeverCalled() => -1;
}

public static class Policy
{
    public static int Pinned() => 7;
}
