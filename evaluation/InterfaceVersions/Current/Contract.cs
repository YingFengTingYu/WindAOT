public readonly record struct Options(int Count);

public interface IChannel
{
    int Read(int count);
    int Move(int count);
}

public interface ITransfer : IChannel, System.IDisposable
{
    int Send(string topic, Options options);
    int Send(string topic, string message);
    int Move(long count);
}

public sealed class Slots<T>
{
    public static int Value;
    public int Bias;
    public static uint Changed = 89;
    static Slots() => Value = 41;
}
