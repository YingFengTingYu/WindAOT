using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private void SocketOperation(string name, TypeReference result, Value[] args, Value receiver)
    {
        string r = receiver.Name;
        string X(int index = 0) => args[index].Name;
        string call = name switch
        {
            "Initialize" => $"set_resource({r}, new WinSocket())",
            "Abort" => $"socket_abort({r})",
            "Connect" => $"socket_connect({r}, {X()})",
            "Send" => $"socket_send({r}, addr({X()}), {X(1)}, {X(2)})",
            "Receive" => $"socket_receive({r}, addr({X()}), {Pointer(args[1])}, {Pointer(args[2])}, {Pointer(args[3])})",
            _ => throw new Diagnostic($"Unsupported socket operation '{name}'.")
        };
        Push(result, call);
        Check();
    }

    private bool NetworkOperation(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr) { Push(create ? env.Owner : result, expr); Check(); return true; }
        if (owner == "System.Net.WebSockets.WebSocketException" && create && p.Length == 1 && p[0].MetadataType == MetadataType.Int32)
            return Return($"native_error({c.Describe(env.Owner).Name}, {X()}, nullptr)");
        if (owner != "System.Uri") return false;
        if (name is "get_AbsoluteUri" or "get_AbsolutePath" or "get_PathAndQuery" or "get_Query" or
            "get_Fragment" or "get_Host" or "get_Port" or "get_Scheme")
            Guard($"resource<UriInfo>({r})->scheme.empty()", "InvalidOperationException");
        switch (name)
        {
            case ".ctor" when create && p[0].MetadataType == MetadataType.String:
                var ex = c.Describe(env.Owner.Definition().Module.GetType("System.UriFormatException"));
                return Return($"uri_parse({c.Describe(env.Owner).Name}, {X()}, {(p.Length == 2 ? X(1) : "1u")}, nullptr, {ex.Name})");
            case "TryCreate" when p[0].MetadataType == MetadataType.String && p.Length == 3:
                return Return($"uri_parse({c.Describe(env.Owner).Name}, {X()}, {X(1)}, {Pointer(a[2])}, 0) != nullptr");
            case "ToString": return Return($"uri_text({r})");
            case "get_OriginalString": return Return($"from_wide(resource<UriInfo>({r})->original)");
            case "get_AbsoluteUri": return Return($"from_wide(resource<UriInfo>({r})->absolute)");
            case "get_AbsolutePath": return Return($"from_wide(resource<UriInfo>({r})->path)");
            case "get_PathAndQuery": return Return($"from_wide(resource<UriInfo>({r})->target)");
            case "get_Query": return Return($"from_wide(resource<UriInfo>({r})->query)");
            case "get_Port": return Return($"resource<UriInfo>({r})->port");
            case "get_IsAbsoluteUri": return Return($"!resource<UriInfo>({r})->scheme.empty()");
            case "get_Fragment": return Return($"from_wide(resource<UriInfo>({r})->fragment)");
            case "get_Host": return Return($"from_wide(resource<UriInfo>({r})->host)");
            case "get_Scheme": return Return($"from_wide(resource<UriInfo>({r})->scheme)");
            case "EscapeDataString": return Return($"uri_escape({X()}, true)");
            case "UnescapeDataString": return Return($"uri_escape({X()}, false)");
            case "IsHexDigit": return Return($"hex_digit({X()}) >= 0");
            case "FromHex":
                Guard($"hex_digit({X()}) < 0", "ArgumentException");
                return Return($"hex_digit({X()})");
        }
        return false;
    }
}
