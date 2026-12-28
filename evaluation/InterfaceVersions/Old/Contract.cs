public interface ITransfer
{
    int Send(string topic, int? count);
    int Send(string topic, string message);
}
