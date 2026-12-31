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

// No method requests the open handle and no closed instance exists.
public sealed class DefinitionAttribute(Type definition) : Attribute
{
    public Type Definition { get; } = definition;
    public Type[]? Related { get; set; }
}

internal interface IBinding<T> { }
internal sealed class Pair<TKey, TValue> { }

[Definition(typeof(IBinding<>), Related = new[] { typeof(Pair<,>) })]
public sealed class Mapping { }

// The helper's definition sorts after the provider and is only present in
// this definition's attribute blob. Neither type needs a closed instance.
internal sealed class ZHelper<T> { }

[Definition(typeof(ZHelper<>))]
public sealed class GenericMapping<T> { }

// The only producer of this attribute is a definition; a bound reader
// still has to construct the row when the provider is passed as a Type.
public sealed class RuntimeMappingAttribute(Type helper) : Attribute
{
    public Type Helper { get; } = helper;
}

internal interface IRuntimeHelper<T> { }

[RuntimeMapping(typeof(IRuntimeHelper<>))]
public interface IRuntimeMapping<T> { }
