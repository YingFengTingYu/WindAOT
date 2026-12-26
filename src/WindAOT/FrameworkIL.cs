using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal bool FrameworkBody(TypeReference owner, string name)
    {
        if (FrameworkIL(owner)) return true;
        string type = owner.GetElementType().FullName;
        if (name == "GetEnumerator" && type is "System.Span`1" or "System.ReadOnlySpan`1") return true;
        if ((type == "System.Math" && name == "DivRem") || (type == "System.MemoryExtensions" && name is "CopyTo" or "AsSpan"))
            return true;
        if (!Windows) return false;
        return type switch
        {
            "System.String" => name == "EnumerateRunes",
            "System.Collections.Generic.Comparer`1" => name is ".ctor" or "Create",
            "System.Security.Cryptography.CryptographicOperations" => name == "FixedTimeEquals",
            "System.Runtime.CompilerServices.RuntimeHelpers" => name == "GetSubArray",
            "System.Numerics.BitOperations" => name == "Log2Ceiling",
            "System.MemoryExtensions" => name is "AsMemory" or "EnumerateRunes" or "Overlaps",
            "System.Runtime.InteropServices.MemoryMarshal" => name is "TryGetMemoryManager" or "TryGetArray",
            "System.Runtime.InteropServices.CollectionsMarshal" => name == "SetCount",
            "System.Array" => name is "GetEnumerator" or "AsReadOnly" or "FindAll" or "ConvertAll" or "Exists" or "FindIndex" or "Reverse",
            _ => false
        };
    }

    // These types use their own managed method bodies and field layouts. Their leaf operations
    // still go through the intrinsic table. Never silently use a host executable implementation.
    internal bool FrameworkIL(TypeReference type)
    {
        if (type.IsArray || !type.Framework()) return false;
        var name = type.GetElementType().FullName;
        if (name is "System.Span`1/Enumerator" or "System.ReadOnlySpan`1/Enumerator") return true;
        if (name is "System.Int128" or "System.UInt128" or "System.Half" or "System.Index" or "System.Range" or "System.Text.UnicodeUtility")
            return true;
        if (name is "System.Numerics.NumericsHelpers" or "System.Collections.Generic.Stack`1" or "System.Collections.Generic.Stack`1/Enumerator"
            || name.StartsWith("System.Numerics.BigInteger", StringComparison.Ordinal)) return true;
        if (!Windows) return false;
        if (name is "System.Random/ImplBase" or "System.Random/CompatSeedImpl" or "System.Random/CompatPrng") return true;
        if (name is "System.DateTime" or "System.DateTimeOffset") return true;
        if (name == "System.Threading.SpinWait") return true;
        if (name is "System.Drawing.Point" or "System.Drawing.Size" or "System.Drawing.Rectangle") return true;
        if (name is "System.Text.Unicode.Utf16Utility" or "System.Net.WebSockets.ValueWebSocketReceiveResult") return true;
        if (name is "System.Text.Json.JsonDocumentOptions" or "System.Text.Json.JsonWriterOptions" or "System.Text.Json.Nodes.JsonNodeOptions") return true;
        if (name is "System.IO.Stream" or "System.IO.Stream/NullStream" or "System.IO.MemoryStream" or "System.IO.BinaryReader" or "System.IO.SeekOrigin" or "System.Version") return true;
        if (name is "System.IO.TextReader" or "System.IO.TextReader/NullTextReader" or "System.IO.StringReader" or
            "System.IO.StreamReader" or "System.IO.StreamReader/NullStreamReader") return true;
        if (name is "System.IO.Enumeration.FileSystemName" or "System.Text.ValueStringBuilder") return true;
        if (name.StartsWith("System.Linq.", StringComparison.Ordinal)) return true;
        if (name is "System.ReadOnlyMemory`1" or "System.Memory`1" or "System.Buffers.MemoryManager`1"
            or "System.GenericEmptyEnumeratorBase" or "System.Collections.Generic.BitHelper") return true;
        return name.Split('/')[0] is
            "System.Collections.Generic.SegmentedArrayBuilder`1" or
            "System.SZGenericArrayEnumerator`1" or "System.SZGenericArrayEnumeratorBase" or
            "System.GenericEmptyEnumerator`1" or "System.Collections.Generic.GenericEmptyEnumerator`1" or
            "System.Collections.Generic.Dictionary`2" or "System.Collections.Generic.HashSet`1" or
            "System.Collections.Generic.KeyValuePair`2" or "System.Collections.HashHelpers" or
            "System.Collections.Generic.EnumerableHelpers" or "System.Collections.Generic.SortedSet`1" or
            "System.Collections.Generic.SortedDictionary`2" or "System.Collections.Generic.TreeSet`1" or
            "System.Collections.Generic.ComparisonComparer`1" or
            "System.Collections.Generic.ArrayBuilder`1" or "System.Collections.Generic.Dictionary" or
            "System.Collections.Generic.List`1" or
            "System.Collections.Generic.Queue`1" or "System.Collections.Generic.LinkedList`1" or
            "System.Collections.Generic.LinkedListNode`1" or "System.Collections.ObjectModel.ReadOnlyCollection`1" or
            "System.Collections.ObjectModel.ReadOnlyDictionary`2" or
            "System.ArrayEnumerator" or "System.Collections.DictionaryEntry" or
            "System.ArraySegment`1" or "System.TimeSpan" or
            "System.Text.Rune" or "System.Text.StringRuneEnumerator" or "System.Text.SpanRuneEnumerator" or
            "System.Collections.Generic.CollectionExtensions";
    }
}

internal sealed partial class MethodEmitter
{
    private bool ThrowHelper(string owner, string name)
    {
        if (owner is not ("System.ThrowHelper" or "System.Collections.Generic.ThrowHelper" or "System.ArgumentOutOfRangeException"
            or "System.ArgumentException" or "System.ArgumentNullException" or "System.ObjectDisposedException") ||
            !name.StartsWith("Throw", StringComparison.Ordinal) || name.StartsWith("ThrowIf", StringComparison.Ordinal)) return false;
        string? type = name switch
        {
            _ when name.Contains("ArraySegmentCtor") => "ArgumentException",
            _ when name.Contains("EndOfFile") => "System.IO.EndOfStreamException",
            _ when name.Contains("ObjectDisposed") => "ObjectDisposedException",
            _ when name.Contains("ArgumentNull") => "ArgumentNullException",
            _ when name.Contains("ArgumentOutOfRange") || name.Contains("IndexArgument") || name.Contains("StartIndexArgument")
                || name.Contains("CountArgument") => "ArgumentOutOfRangeException",
            _ when name.Contains("InvalidOperation") || name.Contains("EmptyStack") || name.Contains("EmptyQueue") => "InvalidOperationException",
            _ when name.Contains("Argument") || name.Contains("DuplicateKey") => "ArgumentException",
            _ when name.Contains("Overflow") => "OverflowException",
            _ when name.Contains("IndexOutOfRange") => "IndexOutOfRangeException",
            _ when name.Contains("NotSupported") => "NotSupportedException",
            _ when name.Contains("OutOfMemory") => "OutOfMemoryException",
            _ when name.Contains("Format") => "FormatException",
            _ when name.Contains("DivideByZero") => "DivideByZeroException",
            _ when name.Contains("KeyNotFound") => "System.Collections.Generic.KeyNotFoundException",
            _ => null
        };
        if (type == null) return false;
        var descriptor = c.Describe(c.SystemType(type.Contains('.') ? type : "System." + type));
        Line($"raise({descriptor.Name});");
        Check();
        return true;
    }
}
