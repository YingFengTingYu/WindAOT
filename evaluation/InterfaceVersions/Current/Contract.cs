public readonly record struct Options(int Count);

public interface ITransfer
{
    int Send(string topic, Options options);
    int Send(string topic, string message);
}
