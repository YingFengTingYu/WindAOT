namespace LateBinding;
public sealed class HiddenTarget {
    private readonly int value;
    private HiddenTarget(int value) { this.value=value; }
    private int Add(int x) => value+x;
}
