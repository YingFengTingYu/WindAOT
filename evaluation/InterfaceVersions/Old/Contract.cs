public interface IChannel
{
    int Read(int count);
}

public interface ITransfer : IChannel, System.IDisposable
{
    int Send(string topic, int? count);
    int Send(string topic, string message);
    int Move(int count);
}

public sealed class Slots<T>
{
    public int Value;
    public int Bias;
    public int Changed;
}
