using Mono.Cecil;
using System.Text;

namespace WindAOT;

// Closed-world late binding for non-indexed properties and methods on program
// types. The binder only chooses among precompiled, type-checked call sites.
internal sealed partial class Compiler
{
    private readonly HashSet<string> methodNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> propertyNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<bool, Layout> memberTypes = [];
    private readonly HashSet<(int, int)> scannedMembers = [];
    private readonly List<MemberRow> memberRows = [];
    private bool stringProperties;
    internal bool IndirectInvocation { get; set; }
    private bool MemberLookup => memberTypes.Count != 0;
    private sealed record MemberRow(Layout Owner, string Name, bool Property, MethodPlan Method, string? Initializer);

    internal void RegisterLookup(bool property, string? name, TypeReference result)
    {
        if (property)
        {
            if (name == null) stringProperties = true;
            else propertyNames.Add(name);
        }
        else if (name != null) methodNames.Add(name);
        else throw new Diagnostic("A method lookup on a runtime type requires a constant name.");
        memberTypes[property] = Describe(result);
    }

    private void DiscoverMembers()
    {
        if (!MemberLookup)
        {
            if (IndirectInvocation) Issue("Reflection", "An indirect invocation needs a reachable member lookup.");
            return;
        }
        foreach (var name in new[] { "AmbiguousMatchException", "TargetInvocationException", "TargetException", "TargetParameterCountException" })
            Describe(SystemType("System.Reflection." + name));
        // A string passed through a user helper may no longer be a constant at
        // the GetProperty instruction. Retain public getters named by reachable
        // literals in that case. Never load a module or synthesize code at run time.
        if (stringProperties) propertyNames.UnionWith(literals.Keys);
        foreach (var owner in layouts.Values.ToArray())
        {
            var type = owner.Type;
            if (type.IsArray || type.Framework() || type.IsPointer || type.IsByReference) continue;
            var def = type.Definition();
            if (def.Module == Support || def.IsInterface) continue;
            if (propertyNames.Count != 0)
                foreach (var p in def.Properties)
                    if (p.GetMethod is { } getter && p.Parameters.Count == 0 && propertyNames.Contains(p.Name))
                        Include(owner, getter, p.Name, true);
            if (methodNames.Count != 0)
                foreach (var m in def.Methods)
                    if (methodNames.Contains(m.Name)) Include(owner, m, m.Name, false);
        }

        void Include(Layout owner, MethodDefinition m, string name, bool property)
        {
            if (!m.HasBody || m.HasGenericParameters || m.IsAbstract || m.IsConstructor ||
                m.ReturnType.IsByReference || m.ReturnType.IsPointer ||
                m.Parameters.Any(p => p.ParameterType.IsByReference || p.ParameterType.IsPointer)) return;
            if (!scannedMembers.Add((owner.Id, m.MetadataToken.ToInt32()))) return;
            var plan = Request(m, new Binding(owner.Type));
            var init = m.DeclaringType.IsBeforeFieldInit ? null : Initializer(owner.Type);
            foreach (var p in m.Parameters) Describe(plan.Context.Bind(p.ParameterType));
            if (Category(plan.Result) is not (Kind.Void or Kind.Reference)) BoxedLayout(plan.Result);
            memberRows.Add(new(owner, name, property, plan, init));
        }
    }

    private void WriteMemberLookup(StringBuilder sb)
    {
        string ambiguous = Describe(SystemType("System.Reflection.AmbiguousMatchException")).Name;
        string wrapped = Describe(SystemType("System.Reflection.TargetInvocationException")).Name;
        sb.AppendLine("""
            struct MemberRow {
                const wchar_t* name;
                uint32_t owner, type, access;
                bool property;
                Ref cache;
            };
            static MemberRow member_rows[] = {
                {nullptr, 0, 0, 0, false, nullptr},
            """);
        foreach (var row in memberRows)
        {
            var method = row.Method.Definition;
            int access = (method.IsStatic ? 8 : 4) | (method.IsPublic ? 16 : 32) | (method.IsPrivate ? 256 : 0);
            sb.AppendLine($"    {{{WideLiteral(row.Name)}, {row.Owner.Name}, {memberTypes[row.Property].Name}, {access}u, {(row.Property ? 1 : 0)}, nullptr}},");
        }
        sb.AppendLine($$"""
            };
            WA_API Ref lookup_member(uint32_t type, Ref name, uint32_t flags, bool property) {
                if (!name) { raise(E_ArgumentNullException); return nullptr; }
                uint32_t best = 0;
                bool conflict = false;
                for (uint32_t i = 1; i < sizeof(member_rows) / sizeof(member_rows[0]); ++i) {
                    const MemberRow& row = member_rows[i];
                    if (property != row.property || !(row.access & flags & 12) || !(row.access & flags & 48)) continue;
                    if (type != row.owner && ((flags & 2) || (row.access & 256) ||
                        ((row.access & 8) && !(flags & 64)) || !instance(type, row.owner))) continue;
                    if (std::wcslen(row.name) != name->length ||
                        CompareStringOrdinal(wptr(name), name->length, row.name, -1, (flags & 1) != 0) != CSTR_EQUAL) continue;
                    if (best && row.owner == member_rows[best].owner) conflict = true;
                    else if (!best || instance(row.owner, member_rows[best].owner)) { best = i; conflict = false; }
                }
                if (conflict) { raise({{ambiguous}}); return nullptr; }
                if (!best) return nullptr;
                return shared_instance(member_rows[best].cache, member_rows[best].type, best);
            }
            WA_API Ref invoke_member(Ref info, Ref target, Ref args) {
                if (!info) { raise(E_NullReferenceException); return nullptr; }
                switch (info->length) {
            """);
        for (int i = 0; i < memberRows.Count; ++i) WriteCallCase(sb, memberRows[i], i + 1);
        sb.AppendLine($$"""
                    default: raise(E_NotSupportedException); return nullptr;
                }
                Ref cause = error;
                const Root slots[] = { {&cause, false} };
                Frame frame(slots);
                raise({{wrapped}});
                if (error && error != &out_of_memory) store<Ref>(data(error) + sizeof(Ref), cause);
                return nullptr;
            }
            """);
    }

    private void WriteCallCase(StringBuilder sb, MemberRow row, int id)
    {
        var target = row.Method;
        var parameters = target.Definition.Parameters;
        var values = new List<string>();
        string targetError = Describe(SystemType("System.Reflection.TargetException")).Name;
        string countError = Describe(SystemType("System.Reflection.TargetParameterCountException")).Name;
        sb.AppendLine($"    case {id}u: {{");
        if (!target.Definition.IsStatic)
        {
            sb.AppendLine($"        if (!target || !instance(target->type, {row.Owner.Name})) {{ raise({targetError}); return nullptr; }}");
            values.Add(Category(row.Owner.Type) == Kind.Reference ? "target" : "data(target)");
        }
        sb.AppendLine($"        if ((args ? args->length : 0u) != {parameters.Count}u) {{ raise({countError}); return nullptr; }}");
        for (int i = 0; i < parameters.Count; ++i)
        {
            var item = target.Context.Bind(parameters[i].ParameterType);
            string box = Describe(item).Name;
            sb.AppendLine($"        Ref arg{i} = load<Ref>(data(args) + {i}u * sizeof(Ref));");
            if (Category(item) == Kind.Reference)
            {
                sb.AppendLine($"        if (arg{i} && !instance(arg{i}->type, {box})) {{ raise(E_ArgumentException); return nullptr; }}");
                values.Add($"arg{i}");
            }
            else
            {
                sb.AppendLine($"        if (arg{i} && arg{i}->type != {box}) {{ raise(E_ArgumentException); return nullptr; }}");
                var type = Storage(item);
                values.Add($"arg{i} ? load<{type}>(data(arg{i})) : {type}{{}}");
            }
        }
        if (row.Initializer != null) sb.AppendLine($"        {row.Initializer}(); if (error) break;");
        var kind = Category(target.Result);
        sb.AppendLine($"        {(kind == Kind.Void ? "" : "auto value = ")}{target.Name}({string.Join(", ", values)});");
        sb.AppendLine("        if (error) break;");
        if (kind == Kind.Void) sb.AppendLine("        return nullptr;");
        else if (kind == Kind.Reference) sb.AppendLine("        return value;");
        else
        {
            var roots = Roots("value", target.Result).Select(r => $"{{{r.Address}, {(r.Interior ? "true" : "false")}}}").ToArray();
            if (roots.Length != 0)
                sb.AppendLine($"        const Root slots[] = {{{string.Join(", ", roots)}}}; Frame frame(slots);");
            var (layout, offset) = BoxedLayout(target.Result);
            if (offset > 0) sb.AppendLine("        if (!*addr(value)) return nullptr;");
            sb.AppendLine($"        Ref copy = allocate({layout.Name}, {layout.Size}u);");
            if (kind is Kind.I4 or Kind.I8 or Kind.Native or Kind.F4 or Kind.F8)
                sb.AppendLine($"        if (copy) store<{Storage(target.Result)}>(data(copy), value);");
            else sb.AppendLine($"        if (copy) std::memcpy(data(copy), addr(value) + {offset}u, {layout.Size}u);");
            sb.AppendLine("        return copy;");
        }
        sb.AppendLine("    }");
    }
}
