using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal string EmptyArray(ArrayType array)
    {
        string key = "empty:" + array.Key();
        if (!globals.TryGetValue(key, out var global))
        {
            global = ("empty_" + Describe(array).Name, array);
            globals.Add(key, global);
        }
        return global.Name;
    }
}

internal sealed partial class MethodEmitter
{
    private bool ArrayIntrinsic(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, string self)
    {
        string X(int n) => a[n].Name;
        switch (name)
        {
            case "get_Length": Push(result, $"{self}->length"); return true;
            case "GetValue" when c.Windows && p.Length == 1 && p[0].MetadataType == MetadataType.Int32:
            case "InternalGetValue" when c.Windows && p.Length == 1:
                c.ArrayBoxing = true;
                if (name == "GetValue") Guard($"rank_of({self}) != 1", "ArgumentException");
                Guard($"{X(0)} >= {self}->length", "IndexOutOfRangeException");
                Push(result, $"array_box({self}, uint32_t({X(0)}))");
                Check();
                return true;
            case "get_NativeLength" when c.Windows:
            case "get_LongLength": Push(result, $"{self}->length"); return true;
            case "get_Rank": Push(result, $"rank_of({self})"); return true;
            case "GetLength":
            case "GetLongLength":
            case "GetLowerBound":
            case "GetUpperBound":
                Guard($"{X(0)} >= rank_of({self})", "IndexOutOfRangeException");
                string dimension = $"dimension_of({self}, {X(0)})";
                Push(result, name == "GetUpperBound" ? dimension + " - 1u" :
                    name == "GetLowerBound" ? "0u" : dimension);
                return true;
            case "Empty":
                var array = new ArrayType(env.MethodArgs[0]);
                string cache = c.EmptyArray(array);
                Line($"if (!{cache}) {cache} = new_array({c.Describe(array).Name}, 0u, {c.SizeOf(array.ElementType)}u);");
                Check();
                Push(result, cache);
                return true;
            case "Clear" when p.Length is 1 or 3:
                Guard($"!{X(0)}", "ArgumentNullException");
                if (p.Length == 1) Line($"std::memset(data({X(0)}), 0, {X(0)}->bytes);");
                else
                {
                    Guard($"{X(1)} > {X(0)}->length || {X(2)} > {X(0)}->length - {X(1)}", "IndexOutOfRangeException");
                    string width = $"({X(0)}->bytes / {X(0)}->length)";
                    Line($"if ({X(2)}) std::memset(data({X(0)}) + {X(1)} * {width}, 0, {X(2)} * {width});");
                }
                return true;
            case "Copy" when p.Length is 3 or 5 && p[^1].MetadataType == MetadataType.Int32:
                string src = X(0), dst = X(p.Length == 3 ? 1 : 2);
                string begin = p.Length == 3 ? "0u" : X(1), at = p.Length == 3 ? "0u" : X(3), n = X(p.Length - 1);
                Guard($"!{src} || !{dst}", "ArgumentNullException");
                Guard($"signed_bits({n}) < 0 || signed_bits({begin}) < 0 || signed_bits({at}) < 0", "ArgumentOutOfRangeException");
                Guard($"{begin} > {src}->length || {n} > {src}->length - {begin} || {at} > {dst}->length || {n} > {dst}->length - {at}", "ArgumentException");
                Guard($"{src}->type != {dst}->type", "ArrayTypeMismatchException");
                string stride = $"({src}->bytes / {src}->length)";
                Line($"if ({n}) std::memmove(data({dst}) + {at} * {stride}, data({src}) + {begin} * {stride}, {n} * {stride});");
                return true;
            case "Resize" when p.Length == 2:
                var type = new ArrayType(env.MethodArgs[0]);
                var descriptor = c.Describe(type);
                var old = Temp(type, $"load<Ref>({X(0)})");
                Guard($"signed_bits({X(1)}) < 0", "ArgumentOutOfRangeException");
                Line($"if (!{old.Name} || {old.Name}->length != {X(1)}) {{");
                var next = Temp(type, $"new_array({descriptor.Name}, {X(1)}, {descriptor.Size}u)");
                Check();
                Line($"    if ({old.Name}) std::memcpy(data({next.Name}), data({old.Name}), {old.Name}->bytes < {next.Name}->bytes ? {old.Name}->bytes : {next.Name}->bytes);");
                Line($"    store<Ref>({X(0)}, {next.Name});");
                Line("}");
                return true;
            case "Fill" when p.Length is 2 or 4:
                var item = env.MethodArgs[0];
                string start = p.Length == 2 ? "0u" : X(2);
                string length = p.Length == 2 ? $"{X(0)}->length" : X(3);
                Guard($"!{X(0)}", "ArgumentNullException");
                if (p.Length == 4)
                    Guard($"{start} > {X(0)}->length || {length} > {X(0)}->length - {start}", "ArgumentOutOfRangeException");
                if (c.Category(item) == Kind.Reference)
                    Guard($"{length} && {X(1)} && !array_accepts({X(0)}->type, {X(1)}->type)", "ArrayTypeMismatchException");
                Line($"for (size_t pos = {start}; pos < size_t({start}) + {length}; ++pos)");
                Write(item, $"data({X(0)}) + pos * {c.SizeOf(item)}u", a[1]);
                return true;
            default: return false;
        }
    }
}
