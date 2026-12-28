public readonly record struct Options(int Count);

public interface ITransfer
{
    int Send(string topic, Options options);
    int Send(string topic, string message);
}

public sealed class Slots<T>
{
    public static int Value;
    static Slots() => Value = 41;
}
