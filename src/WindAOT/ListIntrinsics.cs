using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool ListIntrinsic(string name, TypeReference owner, TypeReference result, TypeReference[] p,
        Value[] a, Value? receiver, bool create)
    {
        if (!Meta.List(owner) && !Meta.ListIterator(owner)) return false;
        var item = ((GenericInstanceType)owner).GenericArguments[0];
        string self = receiver?.Name ?? "";
        int width = c.SizeOf(item);
        string storage = c.Storage(item);
        string X(int i = 0) => a[i].Name;
        if (Meta.ListIterator(owner))
        {
            int offset = c.Describe(owner).Fields["_current"].Offset;
            switch (name)
            {
                case "MoveNext":
                    Push(result, $"list_next({self}, {offset}, {width})");
                    Check();
                    return true;
                case "get_Current": Read(item, $"{self} + {offset}"); return true;
                case "Dispose": return true;
                default: return false;
            }
        }
        switch (name)
        {
            case ".ctor" when create && (p.Length == 0 || p.Length == 1 && p[0].MetadataType == MetadataType.Int32):
                var list = c.Describe(owner);
                var array = c.Describe(new ArrayType(item));
                var created = Temp(owner, $"allocate({list.Name}, {list.Size}u)");
                Check();
                Line($"configure_list({created.Name}, {(a.Length == 0 ? "0u" : X())}, {array.Name}, {width}u);");
                Check();
                stack.Add(created);
                return true;
            case "get_Count": Push(result, $"list_size({self})"); return true;
            case "get_Capacity": Push(result, $"items({self})->length"); return true;
            case "EnsureCapacity":
                Push(result, $"reserve_list({self}, {X()}, {width}u)");
                Check();
                return true;
            case "Add":
            case "Insert":
                var index = name == "Add" ? $"list_size({self})" : X();
                Line($"insert_item<{storage}>({self}, {index}, {As(a[^1], item)});");
                Check();
                return true;
            case "get_Item":
            case "set_Item":
                Guard($"{X()} >= list_size({self})", "ArgumentOutOfRangeException");
                var pointer = $"data(items({self})) + size_t({X()}) * {width}u";
                if (name == "get_Item") Read(item, pointer);
                else
                {
                    Write(item, pointer, a[1]);
                    Line($"resize_list({self}, list_size({self}));");
                }
                return true;
            case "RemoveAt":
                Line($"remove_item({self}, {X()}, {width}u);");
                Check();
                return true;
            case "Clear": Line($"clear_list({self});"); return true;
            case "ToArray":
                Push(result, $"list_to_array({self}, {width}u)");
                Check();
                return true;
            case "GetEnumerator":
                var it = Temp(result);
                Line($"{it.Name} = {{}};");
                Line($"store<Ref>(addr({it.Name}), {self});");
                Line($"store<uint32_t>(addr({it.Name}) + sizeof(Ref) + 4, list_version({self}));");
                stack.Add(it);
                return true;
            default: return false;
        }
    }
}
