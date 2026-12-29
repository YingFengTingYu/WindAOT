using System.Runtime.CompilerServices;

internal sealed record Update(int Id, string Title, DateOnly? DueBy, bool Done)
{
    // A different parameter type must not win over an init-only setter.
    private void set_Id(uint value) => throw new Exception("wrong overload");
}

internal static class InitAccessors
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Id")]
    private static extern void SetId(Update item, int id);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Title")]
    private static extern void SetTitle(Update item, string value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DueBy")]
    private static extern void SetDueBy(Update item, DateOnly? value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Done")]
    private static extern void SetDone(Update item, bool done);

    public static void Run()
    {
        var item = new Update(0, "old", null, false);
        SetId(item, 17);
        SetTitle(item, "new");
        SetDueBy(item, new DateOnly(2025, 4, 9));
        SetDone(item, true);
        if (item.Id != 17 || item.Title != "new" || item.DueBy != new DateOnly(2025, 4, 9) || !item.Done)
            throw new Exception("init setter mismatch");
        Console.WriteLine("Init accessors OK");
    }
}
