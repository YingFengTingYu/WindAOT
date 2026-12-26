namespace Rules;

public interface IRule
{
    int Apply(int value);
}

public abstract class Rule(int weight) : IRule
{
    protected int Weight = weight;
    public abstract int Apply(int value);
    public virtual int Bonus() => Weight;
}

public sealed class DoubleRule(int weight) : Rule(weight)
{
    public override int Apply(int value) => value * 2 + Weight;
    public override int Bonus() => base.Bonus() + 2;
}

public sealed class OffsetRule(int weight) : Rule(weight)
{
    public override int Apply(int value) => value + Weight;
}

public struct Accumulator(int start) : IRule
{
    public int Total = start;
    int IRule.Apply(int value) => Total += value;
}

public class Factor<T>(T value)
{
    public T Value = value;
    public virtual T Get() => Value;
}

public sealed class Triple(int value) : Factor<int>(value)
{
    public override int Get() => Value * 3;
}

public static class Score
{
    public static int Run<T>(ref T rule, int value) where T : IRule => rule.Apply(value);
    public static int Invoke(Func<int, int> rule, int amount) => rule(amount);
}
