public interface ITransfer
{
    int Send(string topic, int? count);
    int Send(string topic, string message);
}

public sealed class Slots<T>
{
    public int Value;
    public int Bias;
    public int Changed;
}
