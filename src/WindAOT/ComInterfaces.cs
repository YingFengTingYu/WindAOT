using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private sealed record ComContract(TypeReference Type, string Symbol, Guid Id, List<DispatchSite> Slots);
    private readonly Dictionary<string, ComContract> contracts = [];

    private void PrepareComClass(TypeReference type)
    {
        if (type.Framework() || type.IsArray || type is GenericInstanceType) return;
        var def = type.Definition();
        if (!def.HasCustomAttributes || !def.CustomAttributes.Any(a => a.AttributeType.Name == "GeneratedComClassAttribute")) return;
        for (TypeReference? t = type; t != null && !t.Framework(); t = Base(t))
            foreach (var i in t.Definition().Interfaces)
                if (i.InterfaceType.Definition().CustomAttributes.Any(a => a.AttributeType.Name == "GeneratedComInterfaceAttribute"))
                    PrepareComInterface(i.InterfaceType);
    }

    internal string PrepareComInterface(TypeReference type)
    {
        if (contracts.TryGetValue(type.Key(), out var known)) return known.Symbol;
        var def = type.Definition();
        var attribute = def.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.InteropServices.GuidAttribute");
        if (!def.IsInterface || attribute == null || !Guid.TryParse(attribute.ConstructorArguments[0].Value?.ToString(), out var id))
            throw new Diagnostic($"A COM interface requires a GUID: '{type.FullName}'.");
        var contract = new ComContract(type, $"com_contract_{contracts.Count}", id, []);
        contracts.Add(type.Key(), contract);
        void Append(TypeReference iface)
        {
            var b = new Binding(iface);
            foreach (var parent in iface.Definition().Interfaces) Append(parent.InterfaceType);
            foreach (var method in iface.Definition().Methods.Where(m => !m.IsStatic && m.IsAbstract))
            {
                if (!method.IsPreserveSig || method.ReturnType.MetadataType != MetadataType.Int32 ||
                    method.Parameters.Any(p => Category(p.ParameterType) == Kind.Reference))
                    throw new Diagnostic($"Expected a PreserveSig HRESULT method with ABI-compatible parameters: '{method.FullName}'.");
                Virtual(method, b);
                contract.Slots.Add(virtuals[DispatchKey(method, b)]);
            }
        }
        Append(type);
        return contract.Symbol;
    }

    private void WriteComContracts(StringBuilder sb)
    {
        foreach (var contract in contracts.Values)
        {
            string symbol = contract.Symbol;
            var bytes = contract.Id.ToByteArray();
            sb.AppendLine($"static const byte {symbol}_bytes[] = {{{string.Join(", ", bytes)}}};");
            sb.AppendLine($"WA_API const GUID {symbol} = load<GUID>({symbol}_bytes);");
            var entries = new List<string> { "com_query", "com_add", "com_release" };
            foreach (var site in contract.Slots)
            {
                string fn = symbol + "_slot" + entries.Count;
                entries.Add(fn);
                string parameters = string.Concat(site.Parameters.Select((p, i) => $", {NativeScalar(p)} p{i}"));
                string args = string.Concat(site.Parameters.Select((p, i) => $", p{i}"));
                sb.AppendLine($$"""
                    static HRESULT STDMETHODCALLTYPE {{fn}}(InterfacePointer* self{{parameters}}) {
                        ManagedExecution execution;
                        Ref previous = error;
                        Root roots[] = { {&previous, false} };
                        Frame frame(roots);
                        error = nullptr;
                        uint32_t hr = {{site.Name}}(self->owner->object{{args}});
                        if (error) hr = uint32_t(E_FAIL);
                        error = previous;
                        return HRESULT(hr);
                    }
                    """);
            }
            sb.AppendLine($"static const uintptr_t {symbol}_slots[] = {{");
            foreach (string entry in entries) sb.AppendLine($"    reinterpret_cast<uintptr_t>(&{entry}),");
            sb.AppendLine("};");
        }
        sb.AppendLine("WA_API void com_interfaces(CallableObject& identity) { switch(identity.object->type) {");
        if (contracts.Count > 0)
        {
            foreach (var type in concreteTypes)
            {
                var supported = contracts.Values.Where(c => Assignable(type, c.Type)).ToArray();
                if (supported.Length == 0) continue;
                sb.AppendLine($"    case {Describe(type).Id}u:");
                foreach (var c in supported) sb.AppendLine($"        identity.add({c.Symbol}_slots, {c.Symbol});");
                sb.AppendLine("        break;");
            }
        }
        sb.AppendLine("    default: break; } }");
    }
}
