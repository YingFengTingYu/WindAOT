namespace WindAOT.Managed;

internal readonly struct Optional<T> where T : struct
{
    private readonly bool hasValue;
    private readonly T value;

    public Optional(T value)
    {
        this.value = value;
        hasValue = true;
    }

    public bool HasValue => hasValue;
    public T Value => hasValue ? value : throw new InvalidOperationException();
    public T GetValueOrDefault() => value;
    public T GetValueOrDefault(T fallback) => hasValue ? value : fallback;
}
