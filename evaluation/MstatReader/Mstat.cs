using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace WindAOT.Evaluation.Mstat;

internal readonly record struct Row(string Kind, EntityHandle Token = default, Shape? Owner = null,
    string? Name = null, int? Arity = null, string? Arguments = null, string? Signature = null,
    string? Display = null, Canon Canon = Canon.None, int? Bytes = null, int? Gc = null, int? Eh = null,
    EntityHandle Related = default, string? Symbol = null, string? Header = null, string? RelatedOwner = null,
    string? Assembly = null);

// MSTAT 2.2 stores records as IL instruction sequences in seven global methods.
// https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/MstatObjectDumper.cs
internal sealed class Mstat
{
    private readonly MetadataReader _md;
    private readonly Names _names;
    private readonly PEMemoryBlock _symbols;
    private readonly Dictionary<string, MethodBodyBlock> _tables = new();
    public readonly HashSet<string> AmbiguousAssemblies = new(StringComparer.OrdinalIgnoreCase);

    public Mstat(PEReader pe)
    {
        _md = pe.GetMetadataReader(MetadataReaderOptions.None);
        Version v = _md.GetAssemblyDefinition().Version;
        if (v.Major != 2 || v.Minor != 2) throw new InvalidDataException($"Expected MSTAT 2.2, got {v}.");
        _names = new Names(_md);
        var assemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in _md.AssemblyReferences)
        {
            string name = _names.Assembly(h);
            if (!assemblies.Add(name)) AmbiguousAssemblies.Add(name);
        }
        _symbols = pe.GetSectionData(".names");
        if (_symbols.Length == 0) throw new InvalidDataException("Missing .names section.");
        HashSet<string> expected = ["Methods", "Types", "Blobs", "FrozenObjects", "RvaFields", "ManifestResources", "DeduplicatedMethods"];
        foreach (var handle in _md.MethodDefinitions)
        {
            var definition = _md.GetMethodDefinition(handle);
            string table = _md.GetString(definition.Name);
            if (!expected.Remove(table)) throw new InvalidDataException($"Unexpected or repeated table {table}.");
            _tables.Add(table, pe.GetMethodBody(definition.RelativeVirtualAddress));
        }
        if (expected.Count != 0) throw new InvalidDataException($"Missing tables {string.Join(", ", expected)}.");
    }

    private static int Number(ref BlobReader reader)
    {
        byte op = reader.ReadByte();
        int n = op switch
        {
            >= 0x16 and <= 0x1e => op - 0x16, // ldc.i4.0 ... ldc.i4.8
            0x1f => reader.ReadSByte(),
            0x20 => reader.ReadInt32(),
            _ => throw new InvalidDataException($"Expected a nonnegative ldc.i4 at {reader.Offset - 1}.")
        };
        return n >= 0 ? n : throw new InvalidDataException("Negative size, offset or count.");
    }

    private static EntityHandle Token(ref BlobReader reader)
    {
        if (reader.ReadByte() != (byte)ILOpCode.Ldtoken) throw new InvalidDataException("Expected ldtoken.");
        var result = MetadataTokens.EntityHandle(reader.ReadInt32());
        if (result.IsNil) throw new InvalidDataException("Null entity token.");
        return result;
    }

    private string UserString(ref BlobReader reader)
    {
        if (reader.ReadByte() != (byte)ILOpCode.Ldstr) throw new InvalidDataException("Expected ldstr.");
        var token = MetadataTokens.Handle(reader.ReadInt32());
        if (token.IsNil || token.Kind != HandleKind.UserString) throw new InvalidDataException("Expected user string.");
        return _md.GetUserString((UserStringHandle)token);
    }

    private string Symbol(ref BlobReader reader)
    {
        int offset = Number(ref reader);
        if (offset >= _symbols.Length) throw new InvalidDataException("Invalid .names offset.");
        var text = _symbols.GetReader(offset, _symbols.Length - offset);
        return text.ReadSerializedString() ?? throw new InvalidDataException("Missing symbol name.");
    }

    private MemberReference Member(EntityHandle h, MemberReferenceKind kind)
    {
        if (h.IsNil || h.Kind != HandleKind.MemberReference) throw new InvalidDataException("Expected a MemberRef.");
        var member = _md.GetMemberReference((MemberReferenceHandle)h);
        if (member.GetKind() != kind) throw new InvalidDataException($"Expected a {kind} reference.");
        return member;
    }

    private Row Method(EntityHandle token)
    {
        var reference = token;
        ImmutableArray<Shape> args = [];
        if (token.Kind == HandleKind.MethodSpecification)
        {
            var spec = _md.GetMethodSpecification((MethodSpecificationHandle)token);
            args = spec.DecodeSignature(_names, default);
            reference = spec.Method;
        }

        var method = Member(reference, MemberReferenceKind.Method);
        var owner = _names.Type(method.Parent);
        string name = _md.GetString(method.Name);
        // MemberRef carries the typical definition's signature even on an
        // instantiated owner. Substitute variables only in the display label.
        var sig = method.DecodeMethodSignature(_names, default);
        if (args.Length != sig.GenericParameterCount)
            throw new InvalidDataException($"Unexpected instantiation arity for {owner.Full}.{name}.");
        var effective = owner.Args.IsDefaultOrEmpty && args.IsEmpty
            ? sig : method.DecodeMethodSignature(_names, new Context(owner.Args, args));
        string generic = args.IsEmpty ? "" : "<" + Shape.Join(args, t => t.Short) + ">";
        string label = owner.Display + "." + name + generic + "(" + Shape.Join(effective.ParameterTypes, t => t.Short) + ")";
        return new("method", token, owner, name, sig.GenericParameterCount, Shape.Join(args, t => t.Full),
            Shape.Signature(sig), label, owner.Canon | Shape.Forms(args), Header: $"0x{sig.Header.RawValue:x2}");
    }

    public void Read(Action<Row> emit)
    {
        foreach (var (table, body) in _tables)
        {
            var reader = body.GetILReader();
            while (reader.RemainingBytes != 0)
            {
                int offset = reader.Offset;
                try { ReadRecord(table, ref reader, emit); }
                catch (Exception e) when (e is InvalidDataException or BadImageFormatException or ArgumentException or IndexOutOfRangeException)
                {
                    throw new InvalidDataException($"{table} at IL offset 0x{offset:x}: {e.Message}", e);
                }
            }
        }
    }

    private void ReadRecord(string table, ref BlobReader reader, Action<Row> emit)
    {
        switch (table)
        {
            case "Methods":
                emit(Method(Token(ref reader)) with
                {
                    Bytes = Number(ref reader), Gc = Number(ref reader), Eh = Number(ref reader), Symbol = Symbol(ref reader)
                });
                break;

            case "DeduplicatedMethods":
                // ObjectWriter reports the skipped source and the target that
                // supplies the code. The .names offset belongs to the target.
                var source = Method(Token(ref reader)) with { Kind = "alias" };
                int count = Number(ref reader);
                if (count == 0) throw new InvalidDataException("Empty alias group.");
                for (int i = 0; i < count; i++)
                {
                    var target = Method(Token(ref reader));
                    emit(source with { Related = target.Token, Symbol = Symbol(ref reader), RelatedOwner = target.Owner!.Full });
                }
                break;

            case "Types":
            case "FrozenObjects":
                var token = Token(ref reader);
                var type = _names.Type(token);
                bool frozen = table == "FrozenObjects";
                var row = new Row(frozen ? "frozen" : "type", token, type, Display: type.Display, Canon: type.Canon,
                    Bytes: Number(ref reader), Symbol: Symbol(ref reader));
                if (frozen)
                {
                    var peek = reader;
                    if (peek.ReadByte() == (byte)ILOpCode.Ldtoken)
                    {
                        var owner = Token(ref reader);
                        row = row with { Related = owner, RelatedOwner = _names.Type(owner).Full };
                    }
                    else if (Number(ref reader) != 0) throw new InvalidDataException("Invalid frozen object owner.");
                }
                emit(row);
                break;

            case "RvaFields":
                var fieldToken = Token(ref reader);
                var field = Member(fieldToken, MemberReferenceKind.Field);
                var declaring = _names.Type(field.Parent);
                string fieldName = _md.GetString(field.Name);
                emit(new("field", fieldToken, declaring, fieldName, Signature: field.DecodeFieldSignature(_names, default).Full,
                    Display: declaring.Display + "." + fieldName, Canon: declaring.Canon, Bytes: Number(ref reader),
                    Symbol: Symbol(ref reader), Header: "0x06"));
                break;

            case "ManifestResources":
                var assembly = MetadataTokens.EntityHandle(Number(ref reader));
                emit(new("resource", assembly, Assembly: _names.Assembly(assembly), Name: UserString(ref reader), Bytes: Number(ref reader)));
                break;

            case "Blobs":
                emit(new("blob", Name: UserString(ref reader), Bytes: Number(ref reader)));
                break;
        }
    }
}
