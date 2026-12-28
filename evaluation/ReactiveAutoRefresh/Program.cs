using System.ComponentModel;
using DynamicData;
using DynamicData.Binding;

sealed class Item(long id) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public long Id { get; } = id;
    int _progress;

    public int Progress
    {
        get => _progress;
        set
        {
            if (_progress == value) return;
            _progress = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
        }
    }
}

static class Program
{
    static void Main()
    {
        using var source = new SourceCache<Item, long>(x => x.Id);
        Exception? failure = null;
        int notifications = 0;
        using var subscription = source.Connect()
            .AutoRefresh(x => x.Progress)
            .Filter(x => x.Progress < 100)
            .SortAndBind(out var visible, SortExpressionComparer<Item>.Ascending(x => x.Id))
            .Subscribe(_ => ++notifications, error => failure = error);
        void Check(bool valid)
        {
            if (failure != null) throw failure;
            if (!valid) throw new Exception("unexpected visible items");
        }
        Check(visible.Count == 0);
        var second = new Item(2);
        var first = new Item(1);
        source.AddOrUpdate(second);
        source.AddOrUpdate(first);
        Check(visible.Count == 2 && visible[0] == first && visible[1] == second);
        Console.WriteLine("Initial subscriptions passed");

        first.Progress = 100;
        Check(visible.Count == 1 && visible[0] == second);
        first.Progress = 31;
        Check(visible.Count == 2 && visible[0] == first);
        second.Progress = 100;
        Check(visible.Count == 1 && visible[0] == first);
        source.Remove(first);
        Check(visible.Count == 0);
        Console.WriteLine("Filter and sort refresh passed");

        int before = notifications;
        first.Progress = 12;
        Check(notifications == before && visible.Count == 0);
        subscription.Dispose();
        second.Progress = 18;
        Check(notifications == before && visible.Count == 0);
        Console.WriteLine("Unsubscription passed");
    }
}
