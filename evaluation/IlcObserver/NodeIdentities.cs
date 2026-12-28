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

    private string Definition(EcmaType type) => Definition(type, _definitions);

    internal static string Definition(EcmaType type, Dictionary<EcmaType, string> definitions)
    {
        if (definitions.TryGetValue(type, out var definition))
            return definition;
        var md = type.MetadataReader;
        var row = md.GetTypeDefinition(type.Handle);
        string name = md.GetString(row.Name);
        string ns = md.GetString(row.Namespace);
        definition = type.ContainingType is EcmaType parent
            ? Definition(parent, definitions) + "+" + name : ns.Length == 0 ? name : ns + "." + name;
        definitions.Add(type, definition);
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

    internal static string Flag(string flags, string tag) => flags.Length == 0 ? tag : flags + "," + tag;

    internal static string MethodFlags(SRM.MethodDefinition row, string flags)
    {
        if (row.RelativeVirtualAddress == 0) flags = Flag(flags, "no-il");
        if ((row.Attributes & System.Reflection.MethodAttributes.Abstract) != 0 && !flags.Contains("abstract", StringComparison.Ordinal))
            flags = Flag(flags, "abstract");
        if ((row.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0) flags = Flag(flags, "pinvoke");
        return flags;
    }

    internal static string FieldFlags(EcmaField field, string flags) =>
        field.HasEmbeddedSignatureData ? Flag(flags, HasVolatileModifier(field) ? "volatile" : "embedded-signature") : flags;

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
                flags = MethodFlags(row, flags);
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
                    flags = FieldFlags(f, flags);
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

    // Classify once for both consumers. This value only borrows descriptors.
    // Defer all label, flag and member-name formatting until after selection.
    internal readonly record struct Identity(string Role, TypeDesc Owner = null, MethodDesc Method = null,
        FieldDesc Field = null, int Token = 0, EcmaModule Module = null);

    private static Identity DictionaryOwner(string role, TypeSystemEntity owner) =>
        new(role, owner as TypeDesc, owner as MethodDesc);

    internal static Identity Classify(Node node) => node switch
    {
        IMethodBodyNode b => new("body", Method: b.Method),
        ShadowMethodNode s => new("shadow", Method: s.Method),
        MethodGenericDictionaryNode d => new("method-dictionary", Method: d.OwningMethod),
        GenericMethodsHashtableEntryNode g => new("method-lookup", Method: g.Method),
        ExactMethodInstantiationsEntryNode m => new("exact-method-lookup", Method: m.Method),
        RuntimeMethodHandleNode m => new("method-handle", Method: m.Method),
        VirtualMethodUseNode v => new("virtual-use", Method: v.Method),
        GVMDependenciesNode g => new("gvm-use", Method: GvmMethod(g)),
        GenericVirtualMethodImplNode g => new("gvm-implementation", Method: GvmMethod(g)),
        TypeGVMEntriesNode g => new("gvm-owner", g.AssociatedType),
        DispatchCellNode d => new("dispatch-cell", Method: d.TargetMethod),
        InterfaceUseNode i => new("interface-use", i.Type),
        VTableSliceNode t => new("vtable-slice", t.Type),
        NativeLayoutMethodEntryVertexNode n => new("method-layout-entry", Method: n.Method),
        DictionaryLayoutNode d => DictionaryOwner("dictionary-layout", d.OwningMethodOrType),
        ReadyToRunGenericHelperNode h => DictionaryOwner("generic-helper", h.DictionaryOwner),
        MethodMetadataNode m => new("method-metadata", Method: m.Method),
        ReflectedMethodNode m => new("reflectable-method", Method: m.Method),
        FieldMetadataNode f => new("field-metadata", Field: f.Field),
        ReflectedFieldNode f => new("reflectable-field", Field: f.Field),
        NotReadOnlyFieldNode f => new("field-not-readonly", Field: f.Field),
        FieldRvaDataNode f => new("field-rva", Field: f.Field),
        MethodParameterMetadataNode p => new("parameter-metadata",
            Token: MetadataTokens.GetToken(p.Parameter.ParameterHandle), Module: p.Parameter.Module),
        CustomAttributeMetadataNode a => new("attribute-metadata",
            Token: MetadataTokens.GetToken(a.CustomAttribute.CustomAttributeHandle), Module: a.CustomAttribute.Module),
        PropertyMetadataNode p => new("property-metadata", p.Property.OwningType,
            Token: MetadataTokens.GetToken(p.Property.Handle)),
        EventMetadataNode e => new("event-metadata", e.Event.OwningType,
            Token: MetadataTokens.GetToken(e.Event.Handle)),
        TypeGenericDictionaryNode d => new("type-dictionary", d.OwningType),
        GenericStaticBaseInfoNode s => new("generic-statics", s.Type),
        GCStaticsNode s => new("gc-statics", s.Type),
        NonGCStaticsNode s => new("non-gc-statics", s.Type),
        TypeThreadStaticIndexNode s => new("thread-statics", s.Type),
        TypeMetadataNode t => new("type-metadata", t.Type),
        ReflectedTypeNode t => new("reflectable-type", t.Type),
        IEETypeNode t => new(node is ConstructedEETypeNode ? "constructed" : "type", t.Type),
        IMethodNode m => new("method-symbol", Method: m.Method),
        _ => new("")
    };

    internal static string NodeFlags(Node node, NodeFactory factory, bool final)
    {
        switch (node)
        {
            case IMethodBodyNode body:
                string flags = body.Method.IsSharedByGenericInstantiations ? "shared" : "";
                if (body is ScannedMethodNode { Exception: { } error })
                    flags = Flag(flags, "scan-exception=" + error.GetType().Name);
                if (final && factory.ObjectInterner.GetDeduplicatedSymbol(factory, body) != body)
                    flags = Flag(flags, "folded");
                return flags;
            case ShadowMethodNode s:
                return s is ShadowConcreteMethodNode ? "concrete" : "nonconcrete";
            case ReadyToRunGenericHelperNode h:
                return h.Id + (factory.MarkingComplete && h.HandlesInvalidEntries(factory) ? ",invalid-entries" : "");
            case MethodMetadataNode m:
                return m.HasConditionalStaticDependencies ? "" : "minimal";
            default:
                return "";
        }
    }

    public void VisitNode(Node node)
    {
        string label = Label(node);
        var entry = Classify(node);
        string name = node switch
        {
            PropertyMetadataNode p => p.Property.Name,
            EventMetadataNode e => e.Event.Name,
            _ => ""
        };
        Row(label, node.GetType().Name, entry.Role, entry.Owner, entry.Method, entry.Field,
            entry.Token, name, NodeFlags(node, _factory, _final), module: entry.Module);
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
