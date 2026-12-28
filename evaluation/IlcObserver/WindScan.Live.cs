// Built inside the pinned ILCompiler.Compiler with the shared host contract.
// Keep all compiler objects and PE readers in the scanner's load context.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using ILCompiler.DependencyAnalysis;
using Internal.TypeSystem;
using Internal.TypeSystem.Ecma;
using WindAOT.ILC;
using Node = ILCompiler.DependencyAnalysisFramework.DependencyNodeCore<ILCompiler.DependencyAnalysis.NodeFactory>;

namespace ILCompiler;

public sealed partial class WindScan
{
    internal void WriteLive(ImmutableArray<Node> nodes, NodeFactory factory, IScanReceiver receiver)
    {
        // A partially delivered scan must never be committed by End.
        receiver.Begin(_os, _architecture, _features, nodes.Length, _rootFileHash);
        var writer = new LiveWriter(factory, receiver);
        for (int id = 0; id < nodes.Length; id++)
            writer.Visit(id, nodes[id]);
        receiver.End();
    }

    private sealed class LiveWriter(NodeFactory factory, IScanReceiver receiver)
    {
        private readonly Dictionary<PEReader, ModuleUse> _use = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<EcmaModule, (string Name, Guid Mvid)> _modules = new();
        private readonly Dictionary<EcmaType, string> _definitions = new();
        private readonly Dictionary<TypeDesc, ScanType> _types = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<MethodDesc, ScanType[]> _methodArguments = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<EcmaMethod, string> _methodFlags = new();

        internal void Visit(int id, Node node)
        {
            var entry = NodeIdentities.Classify(node);
            if (entry.Role.Length == 0) return;
            EcmaModule module = entry.Module;
            TypeDesc owner = entry.Owner;
            int token = entry.Token;
            EcmaMethod method = null;
            EcmaField field = null;
            if (entry.Method != null)
            {
                method = entry.Method.GetTypicalMethodDefinition() as EcmaMethod;
                if (method == null) return;
                module = method.Module;
                token = MetadataTokens.GetToken(method.Handle);
                owner = entry.Method.OwningType;
            }
            else if (entry.Field != null)
            {
                field = entry.Field.GetTypicalFieldDefinition() as EcmaField;
                if (field == null) return;
                module = field.Module;
                token = MetadataTokens.GetToken(field.Handle);
                owner = entry.Field.OwningType;
            }
            else if (owner != null && owner.GetTypeDefinition() is EcmaType definition)
            {
                module = definition.Module;
                // Property and event nodes already carry their own ECMA token.
                if (token == 0) token = MetadataTokens.GetToken(definition.Handle);
            }
            if (token == 0 || module == null) return;

            var pe = module.PEReader;
            if (!_use.TryGetValue(pe, out var use))
                _use.Add(pe, use = receiver.UseModule(pe));
            if (use != ModuleUse.Application && (use != ModuleUse.Framework || method == null
                || entry.Role is not ("body" or "shadow" or "reflectable-method" or "method-handle"
                    or "gvm-implementation" or "gvm-use" or "method-metadata")))
                return;

            // No DGML labels, display signatures or type-name strings before
            // the filter. Only the metadata owner and arguments need encoding.
            string flags = NodeIdentities.NodeFlags(node, factory, final: false);
            if (method != null)
            {
                string attributes = MethodFlags(method);
                if (attributes.Length != 0) flags = NodeIdentities.Flag(flags, attributes);
            }
            else if (field != null)
            {
                try { flags = NodeIdentities.FieldFlags(field, flags); }
                catch (Exception ex) when (ex is TypeSystemException or BadImageFormatException)
                {
                    flags = NodeIdentities.Flag(flags, "signature-error=" + ex.GetType().Name);
                }
            }

            var value = new ScanNode(id, entry.Role, node.GetType().Name, token,
                owner == null ? null : Encode(owner), MethodArguments(entry.Method), flags);
            receiver.Accept(pe, in value);
        }

        private string MethodFlags(EcmaMethod method)
        {
            if (_methodFlags.TryGetValue(method, out var flags)) return flags;
            var row = method.Module.MetadataReader.GetMethodDefinition(method.Handle);
            flags = NodeIdentities.MethodFlags(row, "");
            try
            {
                if (method.Signature.HasEmbeddedSignatureData)
                    flags = NodeIdentities.Flag(flags, "embedded-signature");
            }
            catch (Exception ex) when (ex is TypeSystemException or BadImageFormatException)
            {
                flags = NodeIdentities.Flag(flags, "signature-error=" + ex.GetType().Name);
            }
            _methodFlags.Add(method, flags);
            return flags;
        }

        private ScanType[] MethodArguments(MethodDesc method)
        {
            if (method == null || !method.HasInstantiation || method.IsGenericMethodDefinition)
                return Array.Empty<ScanType>();
            if (!_methodArguments.TryGetValue(method, out var args))
                _methodArguments.Add(method, args = EncodeArguments(method.Instantiation));
            return args;
        }

        private ScanType[] EncodeArguments(Instantiation args)
        {
            if (args.Length == 0) return Array.Empty<ScanType>();
            var result = new ScanType[args.Length];
            for (int i = 0; i < result.Length; i++) result[i] = Encode(args[i]);
            return result;
        }

        private ScanType Encode(TypeDesc type)
        {
            if (!_types.TryGetValue(type, out var value))
                _types.Add(type, value = Create(type));
            return value;
        }

        private ScanType Create(TypeDesc type)
        {
            static ScanType Shape(TypeForm form, ScanType[] arguments, int rank = 0) =>
                new(form, "", Guid.Empty, 0, "", arguments, rank);
            switch (type)
            {
                case ArrayType array:
                    return Shape(array.IsSzArray ? TypeForm.SzArray : TypeForm.MdArray,
                        [Encode(array.ElementType)], array.Rank);
                case ParameterizedType parameter:
                    return Shape(parameter.IsByRef ? TypeForm.ByRef : TypeForm.Pointer, [Encode(parameter.ParameterType)]);
                case GenericParameterDesc parameter:
                    return Shape(parameter.Kind == GenericParameterKind.Method ? TypeForm.MethodParameter : TypeForm.TypeParameter,
                        Array.Empty<ScanType>(), parameter.Index);
                case SignatureVariable variable:
                    return Shape(variable.IsMethodSignatureVariable ? TypeForm.MethodParameter : TypeForm.TypeParameter,
                        Array.Empty<ScanType>(), variable.Index);
                case FunctionPointerType pointer:
                    var signature = pointer.Signature;
                    var args = new ScanType[signature.Length + 1];
                    args[0] = Encode(signature.ReturnType);
                    for (int i = 0; i < signature.Length; i++) args[i + 1] = Encode(signature[i]);
                    return Shape(TypeForm.FunctionPointer, args, (int)signature.Flags);
                case CanonBaseType canonical:
                    bool universal = canonical.IsCanonicalSubtype(CanonicalFormKind.Universal);
                    return new ScanType(universal ? TypeForm.UniversalCanon : TypeForm.Canon,
                        "System.Private.CoreLib", Guid.Empty, 0,
                        universal ? "System.__UniversalCanon" : "System.__Canon", Array.Empty<ScanType>());
                case RuntimeDeterminedType determined:
                    // This is a template substitution, not a closed owner.
                    return Shape(TypeForm.Synthetic,
                        [Encode(determined.CanonicalType), Encode(determined.RuntimeDeterminedDetailsType)]);
            }

            if (type.GetTypeDefinition() is not EcmaType definition)
                return Shape(TypeForm.Synthetic, Array.Empty<ScanType>());
            var module = definition.Module;
            if (!_modules.TryGetValue(module, out var identity))
            {
                var reader = module.MetadataReader;
                var row = reader.GetModuleDefinition();
                identity = (reader.IsAssembly ? reader.GetString(reader.GetAssemblyDefinition().Name) : reader.GetString(row.Name),
                    reader.GetGuid(row.Mvid));
                _modules.Add(module, identity);
            }
            return new ScanType(TypeForm.Definition, identity.Name, identity.Mvid,
                MetadataTokens.GetToken(definition.Handle), NodeIdentities.Definition(definition, _definitions),
                type.IsTypeDefinition || !type.HasInstantiation ? Array.Empty<ScanType>() : EncodeArguments(type.Instantiation));
        }
    }
}
