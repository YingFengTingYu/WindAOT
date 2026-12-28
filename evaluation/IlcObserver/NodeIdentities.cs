// Compiled only into the optional source-built ILC used for comparisons.
// Keep the SDK DGML byte stream intact. Correlate by ordinal and label digest.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using ILCompiler.DependencyAnalysis;
using ILCompiler.DependencyAnalysisFramework;
using Internal.TypeSystem;
using Internal.TypeSystem.Ecma;
using Node = ILCompiler.DependencyAnalysisFramework.DependencyNodeCore<ILCompiler.DependencyAnalysis.NodeFactory>;
using SRM = System.Reflection.Metadata;

namespace ILCompiler;

internal sealed class NodeIdentities : IDependencyAnalyzerLogNodeVisitor<NodeFactory>
{
    private readonly NodeFactory _factory;
    private readonly bool _final;
    private readonly TextWriter _out;
    private readonly Dictionary<EcmaModule, (string Name, string Mvid)> _modules = new();
    private readonly Dictionary<EcmaType, string> _definitions = new();
    private int _next;
    internal int Next => _next;
    internal IEnumerable<EcmaModule> Modules => _modules.Keys;

    internal NodeIdentities(NodeFactory factory, TextWriter output, bool final)
    {
        _factory = factory;
        _final = final;
        _out = output;
        _out.WriteLine("id\tlabelHash\tkind\trole\tassembly\tmvid\ttoken\tdefinition\towner\tname\tarity\targuments\tsignature\theader\tflags\tnativeHandle");
    }

    public static void Write(string path, DependencyAnalyzerBase<NodeFactory> graph, NodeFactory factory, bool final)
    {
        using (var nodes = Create(path + ".ids.tsv"))
            graph.VisitLogNodes(new NodeIdentities(factory, nodes, final));
        // Scan results have no final object writer or runtime reflection maps.
        if (final)
        {
            using var maps = Create(path + ".maps.tsv");
            new NodeIdentities(factory, maps, final).WriteMaps();
        }
    }

    internal static StreamWriter Create(string file) =>
        new(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false), 65536);

    private (string Name, string Mvid) Module(EcmaModule module)
    {
        if (!_modules.TryGetValue(module, out var entry))
        {
            var md = module.MetadataReader;
            var mod = md.GetModuleDefinition();
            entry = (md.IsAssembly ? md.GetString(md.GetAssemblyDefinition().Name) : md.GetString(mod.Name),
                md.GetGuid(mod.Mvid).ToString("D"));
            _modules.Add(module, entry);
        }
        return entry;
    }

    private string Definition(EcmaType type)
    {
        if (_definitions.TryGetValue(type, out var definition))
            return definition;
        var md = type.MetadataReader;
        var row = md.GetTypeDefinition(type.Handle);
        string name = md.GetString(row.Name);
        string ns = md.GetString(row.Namespace);
        definition = type.ContainingType is EcmaType parent
            ? Definition(parent) + "+" + name : ns.Length == 0 ? name : ns + "." + name;
        _definitions.Add(type, definition);
        return definition;
    }

    internal static string Escape(string value) => (value ?? "").Replace("\\", "\\\\").Replace("\t", "\\t")
        .Replace("\r", "\\r").Replace("\n", "\\n");

    private string Args(Instantiation args)
    {
        if (args.Length == 0) return "";
        var text = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i != 0) text.Append(',');
            text.Append(TypeName(args[i]));
        }
        return text.ToString();
    }

    private string TypeName(TypeDesc type)
    {
        switch (type)
        {
            case ArrayType a:
                return TypeName(a.ElementType) + (a.IsSzArray ? "[]" : a.Rank == 1 ? "[*]" :
                    "[" + new string(',', a.Rank - 1) + "]");
            case ParameterizedType p:
                return TypeName(p.ParameterType) + (p.IsByRef ? "&" : "*");
            case GenericParameterDesc g:
                return (g.Kind == GenericParameterKind.Method ? "!!" : "!") + g.Index;
            case SignatureVariable s:
                return (s.IsMethodSignatureVariable ? "!!" : "!") + s.Index;
            case FunctionPointerType p:
                return "fnptr:" + Signature(p.Signature);
            case CanonBaseType c:
                return "[System.Private.CoreLib]System." + c.Name.ToString();
        }
        if (type.GetTypeDefinition() is not EcmaType ecma)
            return "[<synthetic>]" + type;
        string identity = "[" + Module(ecma.Module).Name + "]" + Definition(ecma);
        return type.IsTypeDefinition || !type.HasInstantiation
            ? identity : identity + "[" + Args(type.Instantiation) + "]";
    }

    private string Signature(MethodSignature sig)
    {
        var s = new StringBuilder(TypeName(sig.ReturnType)).Append('(');
        for (int i = 0; i < sig.Length; i++)
        {
            if (i != 0) s.Append(',');
            s.Append(TypeName(sig[i]));
        }
        return s.Append(')').ToString();
    }

    private static string Flag(string flags, string tag) => flags.Length == 0 ? tag : flags + "," + tag;

    // Check only leading custom modifiers on the field. Do not resolve new
    // assembly references or mistake a modifier on a nested type for this one.
    private static bool HasVolatileModifier(EcmaField field)
    {
        var md = field.MetadataReader;
        var reader = md.GetBlobReader(md.GetFieldDefinition(field.Handle).Signature);
        reader.ReadSignatureHeader();
        SRM.SignatureTypeCode code;
        while ((code = reader.ReadSignatureTypeCode()) is
            SRM.SignatureTypeCode.OptionalModifier or SRM.SignatureTypeCode.RequiredModifier)
        {
            var token = reader.ReadTypeHandle();
            if (code != SRM.SignatureTypeCode.RequiredModifier) continue;
            if (token.Kind == SRM.HandleKind.TypeDefinition)
            {
                var t = md.GetTypeDefinition((SRM.TypeDefinitionHandle)token);
                if (Matches(t.Namespace, t.Name)) return true;
            }
            else if (token.Kind == SRM.HandleKind.TypeReference)
            {
                var t = md.GetTypeReference((SRM.TypeReferenceHandle)token);
                if (Matches(t.Namespace, t.Name)) return true;
            }
        }
        return false;

        bool Matches(SRM.StringHandle ns, SRM.StringHandle name) =>
            md.StringComparer.Equals(name, "IsVolatile") && md.StringComparer.Equals(ns, "System.Runtime.CompilerServices");
    }

    private void Row(string label, string kind, string role = "", TypeDesc owner = null,
        MethodDesc method = null, FieldDesc field = null, int token = 0, string name = "",
        string flags = "", int? handle = null, EcmaModule module = null)
    {
        int id = _next++;
        string hash = label == null ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(label)));
        string header = "", signature = "", arguments = "", arity = "";
        string assembly = "", mvid = "", definition = "", ownerName = "";
        if (method != null)
        {
            owner = method.OwningType;
            name = method.GetName();
            var typical = method.GetTypicalMethodDefinition();
            if (typical is EcmaMethod m)
            {
                module = m.Module;
                definition = Definition(m.OwningType);
                token = MetadataTokens.GetToken(m.Handle);
                var md = m.Module.MetadataReader;
                var row = md.GetMethodDefinition(m.Handle);
                if (row.RelativeVirtualAddress == 0) flags = Flag(flags, "no-il");
                if ((row.Attributes & System.Reflection.MethodAttributes.Abstract) != 0 && !flags.Contains("abstract", StringComparison.Ordinal))
                    flags = Flag(flags, "abstract");
                if ((row.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0) flags = Flag(flags, "pinvoke");
                try
                {
                    header = "0x" + md.GetBlobReader(row.Signature).ReadByte().ToString("x2");
                    arity = m.Signature.GenericParameterCount.ToString(CultureInfo.InvariantCulture);
                    signature = Signature(m.Signature);
                    if (m.Signature.HasEmbeddedSignatureData) flags = Flag(flags, "embedded-signature");
                }
                catch (Exception ex) when (ex is TypeSystemException or BadImageFormatException)
                {
                    flags = Flag(flags, "signature-error=" + ex.GetType().Name);
                }
            }
            // These are separate generated entrypoints. Record their source
            // without counting them as additional ECMA MethodDefs.
            else if (typical is AsyncMethodVariant v)
                flags = Flag(flags, "async-variant=" + MetadataTokens.GetToken(v.Target.Handle).ToString("x8"));
            else if (typical is ReturnDroppingAsyncThunk thunk)
                flags = Flag(flags, "async-return-drop=" + MetadataTokens.GetToken(thunk.AsyncVariantTarget.Target.Handle).ToString("x8"));
            if (method.HasInstantiation && !method.IsGenericMethodDefinition)
                arguments = Args(method.Instantiation);
        }
        else if (field != null)
        {
            owner = field.OwningType;
            name = field.GetName();
            if (field.GetTypicalFieldDefinition() is EcmaField f)
            {
                module = f.Module;
                definition = Definition(f.OwningType);
                token = MetadataTokens.GetToken(f.Handle);
                try
                {
                    signature = TypeName(f.FieldType);
                    if (f.HasEmbeddedSignatureData)
                        flags = Flag(flags, HasVolatileModifier(f) ? "volatile" : "embedded-signature");
                }
                catch (Exception ex) when (ex is TypeSystemException or BadImageFormatException)
                {
                    flags = Flag(flags, "signature-error=" + ex.GetType().Name);
                }
            }
        }
        if (owner != null)
        {
            ownerName = TypeName(owner);
            if (owner.GetTypeDefinition() is EcmaType t)
            {
                module ??= t.Module;
                if (definition.Length == 0) definition = Definition(t);
                if (token == 0 && method == null && field == null)
                    token = MetadataTokens.GetToken(t.Handle);
            }
            if (token == 0) flags = Flag(flags, "synthetic");
        }
        if (module != null) (assembly, mvid) = Module(module);
        _out.WriteLine(string.Join('\t', id.ToString(CultureInfo.InvariantCulture), hash, kind, role,
            Escape(assembly), mvid, token == 0 ? "" : token.ToString("x8"), Escape(definition),
            Escape(ownerName), Escape(name), arity, Escape(arguments), Escape(signature), header, flags,
            handle?.ToString("x8") ?? ""));
    }

    private string Label(Node node) => Node.GetNodeName(node, _factory);

    public void VisitCombinedNode(Tuple<Node, Node> n) =>
        Row("(" + Label(n.Item1) + ", " + Label(n.Item2) + ")", "condition");

    public void VisitRootNode(string name) => Row(name, "root");

    // Both GVM nodes in dotnet/runtime v11.0.1 store their only identity in
    // a private readonly MethodDesc _method. The build pins that exact source.
    // Read the fields only. Do not replay dependency enumeration on a marked graph.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_method")]
    private static extern ref MethodDesc GvmMethod(GVMDependenciesNode node);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_method")]
    private static extern ref MethodDesc GvmMethod(GenericVirtualMethodImplNode node);

    private string BodyFlags(IMethodBodyNode body)
    {
        string flags = body.Method.IsSharedByGenericInstantiations ? "shared" : "";
        if (body is ScannedMethodNode { Exception: { } error })
            flags = Flag(flags, "scan-exception=" + error.GetType().Name);
        if (_final && _factory.ObjectInterner.GetDeduplicatedSymbol(_factory, body) != body)
            flags = Flag(flags, "folded");
        return flags;
    }

    private void DictionaryOwner(string label, string kind, string role, TypeSystemEntity owner, string flags = "")
    {
        Row(label, kind, role, owner as TypeDesc, method: owner as MethodDesc, flags: flags);
    }

    public void VisitNode(Node node)
    {
        string label = Label(node);
        string k = node.GetType().Name;
        switch (node)
        {
            case IMethodBodyNode b: Row(label, k, "body", method: b.Method, flags: BodyFlags(b)); break;
            case ShadowMethodNode s:
                Row(label, k, "shadow", method: s.Method,
                    flags: s is ShadowConcreteMethodNode ? "concrete" : "nonconcrete");
                break;
            case MethodGenericDictionaryNode d: Row(label, k, "method-dictionary", method: d.OwningMethod); break;
            case GenericMethodsHashtableEntryNode g: Row(label, k, "method-lookup", method: g.Method); break;
            case ExactMethodInstantiationsEntryNode m: Row(label, k, "exact-method-lookup", method: m.Method); break;
            case RuntimeMethodHandleNode m: Row(label, k, "method-handle", method: m.Method); break;
            case VirtualMethodUseNode v: Row(label, k, "virtual-use", method: v.Method); break;
            case GVMDependenciesNode g: Row(label, k, "gvm-use", method: GvmMethod(g)); break;
            case GenericVirtualMethodImplNode g: Row(label, k, "gvm-implementation", method: GvmMethod(g)); break;
            case TypeGVMEntriesNode g: Row(label, k, "gvm-owner", g.AssociatedType); break;
            case DispatchCellNode d: Row(label, k, "dispatch-cell", method: d.TargetMethod); break;
            case InterfaceUseNode i: Row(label, k, "interface-use", i.Type); break;
            case VTableSliceNode t: Row(label, k, "vtable-slice", t.Type); break;
            case NativeLayoutMethodEntryVertexNode n: Row(label, k, "method-layout-entry", method: n.Method); break;
            case DictionaryLayoutNode d: DictionaryOwner(label, k, "dictionary-layout", d.OwningMethodOrType); break;
            case ReadyToRunGenericHelperNode h:
                DictionaryOwner(label, k, "generic-helper", h.DictionaryOwner,
                    h.Id + (_factory.MarkingComplete && h.HandlesInvalidEntries(_factory) ? ",invalid-entries" : ""));
                break;
            case MethodMetadataNode m:
                Row(label, k, "method-metadata", method: m.Method,
                    flags: m.HasConditionalStaticDependencies ? "" : "minimal");
                break;
            case ReflectedMethodNode m: Row(label, k, "reflectable-method", method: m.Method); break;
            case FieldMetadataNode f: Row(label, k, "field-metadata", field: f.Field); break;
            case ReflectedFieldNode f: Row(label, k, "reflectable-field", field: f.Field); break;
            case NotReadOnlyFieldNode f: Row(label, k, "field-not-readonly", field: f.Field); break;
            case FieldRvaDataNode f: Row(label, k, "field-rva", field: f.Field); break;
            case MethodParameterMetadataNode p:
                Row(label, k, "parameter-metadata", module: p.Parameter.Module,
                    token: MetadataTokens.GetToken(p.Parameter.ParameterHandle));
                break;
            case CustomAttributeMetadataNode a:
                Row(label, k, "attribute-metadata", module: a.CustomAttribute.Module,
                    token: MetadataTokens.GetToken(a.CustomAttribute.CustomAttributeHandle));
                break;
            case PropertyMetadataNode p:
                Row(label, k, "property-metadata", p.Property.OwningType,
                    token: MetadataTokens.GetToken(p.Property.Handle), name: p.Property.Name);
                break;
            case EventMetadataNode e:
                Row(label, k, "event-metadata", e.Event.OwningType,
                    token: MetadataTokens.GetToken(e.Event.Handle), name: e.Event.Name);
                break;
            case TypeGenericDictionaryNode d: Row(label, k, "type-dictionary", d.OwningType); break;
            case GenericStaticBaseInfoNode s: Row(label, k, "generic-statics", s.Type); break;
            case GCStaticsNode s: Row(label, k, "gc-statics", s.Type); break;
            case NonGCStaticsNode s: Row(label, k, "non-gc-statics", s.Type); break;
            case TypeThreadStaticIndexNode s: Row(label, k, "thread-statics", s.Type); break;
            case TypeMetadataNode t: Row(label, k, "type-metadata", t.Type); break;
            case ReflectedTypeNode t: Row(label, k, "reflectable-type", t.Type); break;
            case IEETypeNode t: Row(label, k, node is ConstructedEETypeNode ? "constructed" : "type", t.Type); break;
            case IMethodNode m: Row(label, k, "method-symbol", method: m.Method); break;
            default: Row(label, k); break;
        }
    }

    // Mirror TypeMetadataMapNode, ReflectionFieldMapNode, ReflectionInvokeMapNode
    // and ReflectionVirtualInvokeMapNode. A descriptor alone does not
    // imply that a method can be invoked or a field accessed by reflection.
    private void WriteMaps()
    {
        var manager = _factory.MetadataManager;
        foreach (var item in manager.GetTypeDefinitionMapping(_factory))
            if (manager.TypeGeneratesEEType(item.Entity) ||
                _factory.CompilationModuleGroup.ShouldReferenceThroughImportTable(item.Entity))
                Row(null, "type", "type-map", item.Entity, handle: item.MetadataHandle);
        foreach (var item in manager.GetFieldMapping(_factory))
            if (!item.Entity.IsLiteral && !item.Entity.HasRva)
                Row(null, "field", "field-map", field: item.Entity, handle: item.MetadataHandle);
        // The virtual map uses the canonical containing type and the native
        // metadata handle. It has its own filter before the regular map's
        // P/Invoke exclusions. Neither map counts unique physical bodies.
        var virtualKeys = new HashSet<(int Handle, TypeDesc Owner)>();
        var virtualRows = new List<(MethodDesc Method, int Handle, string Flags)>();
        foreach (var item in manager.GetMethodMapping(_factory))
        {
            var m = item.Entity;
            if (!manager.ShouldMethodBeInInvokeMap(m)) continue;
            string flags = m.IsAbstract ? "abstract" : "";
            if (ReflectionVirtualInvokeMapNode.NeedsVirtualInvokeInfo(_factory, m))
            {
                flags = Flag(flags, "virtual");
                var key = (item.MetadataHandle, m.OwningType.ConvertToCanonForm(CanonicalFormKind.Specific));
                if (virtualKeys.Add(key))
                    virtualRows.Add((m, item.MetadataHandle, flags));
            }
            if (m.IsRawPInvoke() || m.IsUnmanagedCallersOnly) continue;
            if (!m.IsAbstract) flags = Flag(flags, "entrypoint");
            if (!manager.HasReflectionInvokeStubForInvokableMethod(m)) flags = Flag(flags, "parameter-interpretation");
            Row(null, "method", "invoke-map", method: m, flags: flags, handle: item.MetadataHandle);
        }
        // Keep the existing type, field and ordinary invoke map ordinals stable.
        foreach (var row in virtualRows)
            Row(null, "method", "virtual-map", method: row.Method, flags: row.Flags, handle: row.Handle);
    }
}
