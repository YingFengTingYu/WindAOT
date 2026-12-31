using System;
using System.Diagnostics.CodeAnalysis;

namespace Contracts;

public abstract class FactoryAttribute : Attribute
{
    public abstract int Create();
}

public interface IValue { int Read(); }

// This provider is outside the runtime pack, regardless of its assembly
// prefix. No caller names the derived attribute or constructs the details.
internal sealed class ConstructAttribute : FactoryAttribute
{
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    private readonly Type details;

    public ConstructAttribute(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type details)
        => this.details = details;

    public override int Create() => ((IValue)Activator.CreateInstance(details)!).Read();
}

internal sealed class Details : IValue
{
    public Details() { }
    public int Read() => 42;
}

[Construct(typeof(Details))]
public sealed class Projected { }

public sealed class Other { }
