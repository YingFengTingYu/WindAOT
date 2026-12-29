using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tokens = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal ClosureReport? ClosureReport { get; }

    internal void FinishClosure(IReadOnlyList<MethodInfo> bodies, CppEmitter? emitter)
    {
        if (ClosureReport is not { } report) return;
        if (emitter == null) ReportResolvedDispatch();
        else ReportResolvedDispatch(emitter.ReportsGvmDispatcher);
        report.Complete(this, bodies, _scanned, _allocatedRefTypes, emitter);
    }
}

internal sealed partial class CppEmitter
{
    internal bool ReportsTypeInfo(ClassInfo type) => TypeInfoSymbolDefined(type.CppTypeInfoName);
}

// Optional diagnostic sink, owned by one TranspileDriver invocation. Integer
// IDs name actual MethodInfo/ClassInfo objects, including auxiliary methods
// and intermediate candidates. Only the final reachable bit denotes admission.
// Store edges as we observe them, never a Cartesian product of call sites.
internal sealed class ClosureReport : IDisposable
{
    private readonly string _directory;
    private readonly bool _measure;
    private readonly Dictionary<MethodInfo, int> _methodIds = new(ReferenceEqualityComparer.Instance);
    private readonly List<MethodInfo> _methods = new();
    private readonly Dictionary<ClassInfo, int> _typeIds = new(ReferenceEqualityComparer.Instance);
    private readonly List<ClassInfo> _types = new();
    private readonly List<StreamWriter> _streams = new();
    private readonly Dictionary<MethodInfo, MethodInfo> _sharingDependencies = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<MethodInfo, (string Kind, int Offset, string Site)> _sharingSites =
        new(ReferenceEqualityComparer.Instance);
    private ReflectionSets? _reflection;
    private readonly StreamWriter _admissions, _scans, _reuse, _targets, _sites, _allocations, _slots;
    private readonly StreamWriter? _members;
    private StreamWriter? _inactiveSlots;
    private StreamWriter? _inactiveRejections;
    private long _rows, _dispatches, _calls;

    internal ClosureReport(string output, bool measure)
    {
        _directory = Directory.CreateDirectory(Path.Combine(output, "closure")).FullName;
        _measure = measure;
        try
        {
            _admissions = Open("admissions", "method\timporter\torigin\tline\tphase");
            _scans = Open("requests", "method\timporter\trevisit");
            _reuse = Open("reuse", "method\trepresentative");
            _targets = Open("dispatch", "kind\tslot\treceiver\ttarget\tcaller\toffset");
            _sites = Open("sites", "kind\tslot\tcaller\toffset");
            _allocations = Open("allocations", "type\timporter\torigin\tline\tphase");
            _slots = Open("slot-roots", "slot\timporter\tcallSite\tbindingSite\tstrips\tphase");
            if (!measure)
                _members = Open("members", "owner\tmodule\townerToken\ttoken\tkind\ttable\tmethod\tdirect\tinvoke\tname\tflags");
        }
        catch { Dispose(); throw; }
    }

    private StreamWriter Open(string table, string header)
    {
        var writer = new StreamWriter(new FileStream(Path.Combine(_directory, table + ".tsv"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false), 65536) { NewLine = "\n" };
        _streams.Add(writer);
        writer.WriteLine(header);
        return writer;
    }

    public void Dispose()
    {
        foreach (var stream in _streams) stream.Dispose();
        _streams.Clear();
    }

    private static string Text(string? s) => (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t")
        .Replace("\r", "\\r").Replace("\n", "\\n");
    private static int Bit(bool state) => state ? 1 : 0;
    private static string Token(EntityHandle h) => h.IsNil ? "" : Tokens.GetToken(h).ToString("x8");

    internal void TypeInfoLayout(TypeInfoTables layout) =>
        layout.WriteLayout(Open("type-layout", "symbol\ttable\trow"), Open("delegate-layout", "symbol\ttable\trow"));

    internal void ContextLayout(Dictionary<string, (int Block, int Start, int Count)> slices, Func<int, string> blockName)
    {
        var writer = Open("context-layout", "symbol\ttable\tstart\tcount");
        foreach (var (symbol, slice) in slices.OrderBy(x => x.Value.Block).ThenBy(x => x.Value.Start))
            writer.WriteLine($"{symbol}\t{blockName(slice.Block)}\t{slice.Start}\t{slice.Count}");
    }

    internal void InactiveSlot(ClassInfo owner, RgctxSlot slot, int readerCount)
    {
        _inactiveSlots ??= Open("inactive-slots", "module\towner\tkind\ttoken\tcheckedMethods");
        _inactiveSlots.WriteLine($"{owner.Module.Index}\t{Text(owner.CppName)}\t{slot.Kind}\t{slot.Token:x8}\t{readerCount}");
    }

    internal void InactiveRejection(ClassInfo group, ClassInfo user, RgctxSlot slot, string reason, MethodInfo? witness)
    {
        _inactiveRejections ??= Open("inactive-rejections", "module\tgroup\towner\tkind\ttoken\treason\twitness\tmethod");
        _inactiveRejections.WriteLine($"{group.Module.Index}\t{Text(group.CppName)}\t{Text(user.CppName)}\t{slot.Kind}\t" +
            $"{slot.Token:x8}\t{reason}\t{Text(witness?.DeclaringClass.CppName)}\t{Text(witness?.Name)}");
    }

    private sealed record ReflectionSets(HashSet<ClassInfo> Roots, HashSet<ClassInfo> Independent,
        HashSet<ClassInfo>? IndependentCtors, HashSet<ClassInfo> SelectedOwners);

    internal void ReflectionDecisions(HashSet<ClassInfo> roots, HashSet<ClassInfo> independent,
        HashSet<ClassInfo>? independentCtors, List<MethodInfo>? selected)
    {
        _reflection = new(roots, independent, independentCtors,
            selected?.Select(m => m.DeclaringClass).ToHashSet() ?? new HashSet<ClassInfo>());
    }

    // No type IDs are added for diagnostics. An owner can be both a root
    // and a selected delegate target. The last two columns account for
    // ordinary, inherited and delegate-type roots before attributing a delta.
    private void WriteReflectionDecisions(Compilation compilation)
    {
        if (_reflection is not { } sets)
            return;
        var rows = Open("reflection-roots", "type\tmembers\tconstructors\troot\tdelegateType\tselectedOwner\tselectedOnlyMembers\tselectedOnlyCtors");
        for (int i = 0; i < _types.Count; i++)
        {
            var type = _types[i];
            bool members = compilation.KeepsReflectionMetadata(type);
            bool ctors = compilation.KeepsConstructorRows(type);
            bool otherMembers = sets.Independent.Contains(type);
            bool otherCtors = sets.IndependentCtors?.Contains(type) ?? true;
            if (otherMembers && !members || otherCtors && !ctors)
                throw new InvalidDataException("A reflection root is missing from the full retention set.");
            if (!members && !ctors)
                continue;
            rows.WriteLine($"{i + 1}\t{Bit(members)}\t{Bit(ctors)}\t{Bit(sets.Roots.Contains(type))}\t" +
                $"{Bit(type.IsDelegate)}\t{Bit(sets.SelectedOwners.Contains(type))}\t" +
                $"{Bit(members && !otherMembers)}\t{Bit(ctors && !otherCtors)}");
        }
        _reflection = null;
    }

    // Capture the first failing edge at the actual sharing decision. A later
    // walk of the final graph may choose a different callee, even a cycle.
    internal void SharingDependency(MethodInfo caller, MethodInfo callee) =>
        _sharingDependencies.TryAdd(caller, callee);

    // Preserve only the cause of the rejected trial. Do not retain exceptions
    // (and their stacks) until the sharing fixed point.
    internal void SharingSite(MethodInfo candidate, SharedBodyTaintException failure)
    {
        if (failure.IlOffset >= 0 && failure.Site is { } site)
            _sharingSites[candidate] = (failure.Kind, failure.IlOffset, site);
    }

    // Planning candidates can disappear from the emitted method set. Their
    // IDs are local to this report and must not allocate ordinary closure IDs.
    internal void SharingDecisions(Compilation compilation, IEnumerable<MethodInfo> eligible)
    {
        var counts = new Dictionary<MethodInfo, (int Users, int Bound, int Hidden)>(ReferenceEqualityComparer.Instance);
        foreach (var user in eligible)
        {
            MethodInfo? donor = user.SharedImpl ?? user.SharedOwner;
            if (donor is null && user.DeclaringClass.SharedOwner is { MembersReady: true } owner)
                owner.MethodByTemplate.TryGetValue(user.Handle, out donor);
            if (donor is null)
                continue;
            var totals = counts.GetValueOrDefault(donor);
            totals.Users++;
            if (user.SharedImpl is not null)
            {
                totals.Bound++;
                if (user.SharedImpl.RgctxParam) totals.Hidden++;
            }
            counts[donor] = totals;
        }
        var ids = new Dictionary<MethodInfo, int>(ReferenceEqualityComparer.Instance);
        foreach (var method in counts.Keys.Concat(compilation.SharedTaint.Keys).Concat(_sharingDependencies.Values))
            ids.TryAdd(method, ids.Count + 1);
        var names = new ClosureNames();
        var table = Open("sharing", "id\tmodule\ttoken\towner\tname\targuments\tusers\tbound\thidden\treason\tdependency");
        var sites = Open("sharing-sites", "id\treason\tilOffset\tsite");
        foreach (var (candidate, id) in ids)
        {
            var totals = counts.GetValueOrDefault(candidate);
            string reason = compilation.SharedTaint.TryGetValue(candidate, out var failure)
                ? failure : totals.Bound != 0 ? "shared" : "unavailable";
            int next = _sharingDependencies.TryGetValue(candidate, out var callee) ? ids[callee] : 0;
            if (_sharingSites.TryGetValue(candidate, out var site) && site.Kind == reason)
                sites.WriteLine($"{id}\t{Text(site.Kind)}\t{site.Offset}\t{Text(site.Site)}");
            string owner = names.Owner(candidate.DeclaringClass, false);
            string args = names.Arguments(candidate.Context.MethodArgs, false);
            table.WriteLine($"{id}\t{candidate.Module?.Index ?? -1}\t{Token(candidate.Handle)}\t{Text(owner)}\t" +
                $"{Text(candidate.Name)}\t{Text(args)}\t{totals.Users}\t{totals.Bound}\t{totals.Hidden}\t{Text(reason)}\t{next}");
        }
        _sharingDependencies.Clear();
        _sharingSites.Clear();
    }

    private int Method(MethodInfo? m)
    {
        if (m == null) return 0;
        if (_methodIds.TryGetValue(m, out int id)) return id;
        _methods.Add(m);
        _methodIds.Add(m, _methods.Count);
        return _methods.Count;
    }

    private int Type(ClassInfo? t)
    {
        if (t == null) return 0;
        if (_typeIds.TryGetValue(t, out int id)) return id;
        _types.Add(t);
        _typeIds.Add(t, _types.Count);
        return _types.Count;
    }

    internal void Admit(MethodInfo method, MethodInfo? importer, string origin, int line, EmitPhase phase) =>
        _admissions.WriteLine($"{Method(method)}\t{Method(importer)}\t{origin}\t{line}\t{phase}");

    internal void Scan(MethodInfo method, MethodInfo? importer, bool revisit) =>
        _scans.WriteLine($"{Method(method)}\t{Method(importer)}\t{Bit(revisit)}");

    internal void Reuse(MethodInfo method, MethodInfo representative) =>
        _reuse.WriteLine($"{Method(method)}\t{Method(representative)}");

    internal void Allocation(ClassInfo type, MethodInfo? importer, string origin, int line, EmitPhase phase) =>
        _allocations.WriteLine($"{Type(type)}\t{Method(importer)}\t{origin}\t{line}\t{phase}");

    internal void Slot(Compilation.GvmDispatch slot, MethodInfo? importer, EmitPhase phase) =>
        _slots.WriteLine($"{Method(slot.Gvm)}\t{Method(importer)}\t{Bit(slot.CallSite)}\t{Bit(slot.BindingSite)}\t{Bit(slot.Strips)}\t{phase}");

    internal void Dispatch(string kind, MethodInfo slot, ClassInfo receiver, MethodInfo target,
        MethodInfo? caller = null, int? offset = null)
    {
        _targets.WriteLine($"{kind}\t{Method(slot)}\t{Type(receiver)}\t{Method(target)}\t{Method(caller)}\t{offset}");
        _dispatches++;
    }

    internal void DispatchSite(string kind, MethodInfo slot, MethodInfo caller, int offset)
    {
        _sites.WriteLine($"{kind}\t{Method(slot)}\t{Method(caller)}\t{offset}");
        _calls++;
    }

    internal void Member(ClassInfo owner, EntityHandle handle, string kind, string table, MethodInfo? method = null,
        bool direct = false, bool invoke = false, string? name = null, string? flags = null)
    {
        _members!.WriteLine($"{Type(owner)}\t{owner.Module.Index}\t{Token(owner.Handle)}\t{Token(handle)}\t{kind}\t{Text(table)}\t" +
            $"{Method(method)}\t{Bit(direct)}\t{Bit(invoke)}\t{Text(name ?? method?.Name)}\t{Text(flags)}");
        _rows++;
    }

    internal void Member(Module module, TypeDefinitionHandle owner, EntityHandle handle, string kind,
        string table, string? name = null)
    {
        _members!.WriteLine($"0\t{module.Index}\t{Token(owner)}\t{Token(handle)}\t{kind}\t{Text(table)}\t0\t0\t0\t{Text(name)}\tdefinition");
        _rows++;
    }

    internal void Complete(Compilation c, IReadOnlyList<MethodInfo> bodies, HashSet<MethodInfo> scanned,
        HashSet<ClassInfo> constructed, CppEmitter? emitter)
    {
        if (_measure != (emitter is null)) throw new InvalidOperationException("Mismatched closure pass");
        var modules = Open("modules", "id\tassembly\tversion\tmvid\tsha256\tframework\tdiet");
        foreach (var module in c.Modules)
        {
            var md = module.Reader;
            string sha = Convert.ToHexStringLower(SHA256.HashData(module.PE.GetEntireImage().GetContent().AsSpan()));
            modules.WriteLine($"{module.Index}\t{Text(module.AssemblyName)}\t{md.GetAssemblyDefinition().Version}\t" +
                $"{md.GetGuid(md.GetModuleDefinition().Mvid):D}\t{sha}\t{Bit(!c.IsUserModule(module))}\t{Bit(module.IsILDietRewritten)}");
        }

        var symbols = Open("bodies", "method\tsymbol");
        var compiled = new HashSet<MethodInfo>(ReferenceEqualityComparer.Instance);
        foreach (var m in bodies)
        {
            symbols.WriteLine($"{Method(m)}\t{Text(m.CppName)}");
            compiled.Add(m);
        }
        foreach (var m in c.Reachable) Method(m);
        foreach (var m in scanned) Method(m);
        foreach (var t in c.Classes) Type(t);
        var names = new ClosureNames();
        ClosureSignatures.Write(Open("definitions", "module\ttoken\tkind\tdefinition\tname\tarity\tsignature\theader\tflags"),
            c.Modules, names);
        var methods = Open("methods", "id\towner\tmodule\ttoken\tname\targuments\tprojectedArguments\thasIL\treachable\tscanned\tbody\tcanonical\tsharedOwner\tsharedImpl\tentry\trgctx\tsynthetic");
        int reachableIL = 0;
        StreamWriter? missing = null, missingFields = null, missingTypes = null;
        // Some generic body representatives and template methods are never
        // admitted as ordinary IL. Append them until every ID is defined.
        for (int i = 0; i < _methods.Count; i++)
        {
            var m = _methods[i];
            if (c.MissingMethod(m) is { } error)
            {
                missing ??= Open("missing-methods", "id\tilOffset\tsignature");
                missing.WriteLine($"{i + 1}\t{error.Offset}\t{Text(error.Signature)}");
            }
            if (c.MissingType(m) is { } type)
            {
                missingTypes ??= Open("missing-types", "id\tilOffset\tassembly\ttype");
                missingTypes.WriteLine($"{i + 1}\t{type.Offset}\t{Text(type.Assembly)}\t{Text(type.Name)}");
            }
            if (c.MissingField(m) is { } field)
            {
                missingFields ??= Open("missing-fields", "id\tilOffset\tsignature\treplacement");
                missingFields.WriteLine($"{i + 1}\t{field.Offset}\t{Text(field.Expected)} {Text(field.Name)}\t{Text(field.Actual)}");
            }
            bool reachable = c.Reachable.Contains(m);
            if (reachable && m.Rva != 0) reachableIL++;
            string args = names.Arguments(m.Context.MethodArgs, false);
            string projection = names.Arguments(m.Context.MethodArgs, true);
            methods.WriteLine($"{i + 1}\t{Type(m.DeclaringClass)}\t{m.Module?.Index ?? -1}\t{Token(m.Handle)}\t{Text(m.Name)}\t" +
                $"{Text(args)}\t{Text(projection)}\t{Bit(m.Rva != 0)}\t{Bit(reachable)}\t{Bit(scanned.Contains(m))}\t" +
                $"{Bit(compiled.Contains(m))}\t{Bit(Compilation.IsCanonicalMethod(m))}\t{Method(m.SharedOwner)}\t" +
                $"{Method(m.SharedImpl)}\t{Method(m.Emittable)}\t{Bit(m.RgctxParam)}\t{Bit(m.IsSynthetic)}");
        }
        var model = new HashSet<ClassInfo>(c.Classes, ReferenceEqualityComparer.Instance);
        var types = Open("types", "id\tmodule\ttoken\tdefinition\towner\tprojectedOwner\tmodel\tconstructed\ttypeInfo\tvalueType\tinterface\tsharedOwner");
        for (int i = 0; i < _types.Count; i++)
        {
            var t = _types[i];
            string ti = emitter == null ? "" : emitter.ReportsTypeInfo(t) ? "1" : "0";
            types.WriteLine($"{i + 1}\t{t.Module?.Index ?? -1}\t{Token(t.Handle)}\t{Text(names.Definition(t.Module!, t.Handle))}\t" +
                $"{Text(names.Owner(t, false))}\t{Text(names.Owner(t, true))}\t{Bit(model.Contains(t))}\t{Bit(constructed.Contains(t))}\t" +
                $"{ti}\t{Bit(t.IsValueType || t.IsEnum)}\t{Bit(t.IsInterface)}\t{Type(t.SharedOwner)}");
        }
        WriteReflectionDecisions(c);
        foreach (var file in _streams) file.Flush();
        var counts = c.DependencyCounts().ToDictionary(r => r.Name, r => r.Count);
        if (reachableIL != counts["reachableIlMethods"] || model.Count != counts["modelTypes"] ||
            constructed.Count != counts["constructedTypes"] || scanned.Count != counts["scannedMethods"])
            throw new InvalidDataException("Closure counts do not match the compiler's final sets.");
        using var summary = new FileStream(Path.Combine(_directory, "summary.json"), FileMode.CreateNew);
        using var json = new Utf8JsonWriter(summary, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber("schema", 1);
        json.WriteString("stage", _measure ? "check" : "emit");
        json.WriteStartObject("dependencies");
        foreach (var (name, count) in counts) json.WriteNumber(name, count);
        json.WriteEndObject();
        json.WriteNumber("methods", _methods.Count);
        json.WriteNumber("types", _types.Count);
        json.WriteNumber("reachable", c.Reachable.Count);
        json.WriteNumber("bodies", bodies.Count);
        if (_measure) json.WriteNull("members");
        else json.WriteNumber("members", _rows);
        json.WriteNumber("dispatch", _dispatches);
        json.WriteNumber("sites", _calls);
        json.WriteEndObject();
    }
}
