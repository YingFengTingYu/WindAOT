using System.Diagnostics.CodeAnalysis;

var table = new Registry();
table.Store(typeof(Pair<,>), typeof(IResult<,>));
table.Archive(typeof(IResult<,>), typeof(Unused<,>));
var pair = (IResult<Left, Right>)table.Create(typeof(IResult<Left, Right>));
return pair.First == typeof(Left) && pair.Second == typeof(Right) ? 100 : 1;

sealed class Registry
{
    private readonly Dictionary<Type, Type> _entries = new();
    private readonly Dictionary<Type, Type> _archive = new();

    public void Store([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementation,
        Type key) => _entries[key] = implementation;

    public void Archive(Type key,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementation)
        => _archive.Add(key, implementation);

    public object Create(Type request)
    {
        var implementation = _entries[request.GetGenericTypeDefinition()];
        return Activator.CreateInstance(implementation.MakeGenericType(request.GetGenericArguments()));
    }
}

sealed class Left;
sealed class Right;
interface IResult<T, U>
{
    Type First { get; }
    Type Second { get; }
}
sealed class Pair<T, U> : IResult<T, U>
{
    public Type First => typeof(T);
    public Type Second => typeof(U);
}
// Registered against the same key in an unread field. The generated native
// bodies should have no reference to the sentinel in this constructor.
sealed class Unused<T, U>
{
    public Unused() => throw new InvalidOperationException("unread registration activated");
}
