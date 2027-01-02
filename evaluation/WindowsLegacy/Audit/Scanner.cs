using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

sealed class Scanner(PEReader pe, MetadataReader reader)
{
    public int Bodies { get; private set; }
    public List<object> Imports { get; } = [];
    public List<object> Lookups { get; } = [];

    private readonly TypeNames types = new();
    private readonly Dictionary<EntityHandle, string> names = [];
    private readonly Dictionary<EntityHandle, List<(MethodDefinitionHandle caller, int offset)>> callers = [];
    private readonly Dictionary<MethodDefinitionHandle, string[]> conditions = [];
    private static readonly Dictionary<ushort, OpCode> codes = typeof(OpCodes)
        .GetFields(BindingFlags.Static | BindingFlags.Public)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));

    private string Name(EntityHandle handle)
    {
        if (names.TryGetValue(handle, out var name)) return name;
        EntityHandle parent;
        StringHandle method;
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                var def = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                parent = def.GetDeclaringType();
                method = def.Name;
                break;
            case HandleKind.MemberReference:
                var reference = reader.GetMemberReference((MemberReferenceHandle)handle);
                parent = reference.Parent;
                method = reference.Name;
                break;
            default:
                throw new InvalidDataException(handle.Kind.ToString());
        }
        return names[handle] = TypeNames.Type(reader, parent) + "::" + reader.GetString(method);
    }

    private static string Token(EntityHandle handle) => MetadataTokens.GetToken(handle).ToString("x8");

    private IEnumerable<string> Platforms(MethodDefinitionHandle handle)
    {
        var method = reader.GetMethodDefinition(handle);
        var owner = reader.GetTypeDefinition(method.GetDeclaringType());
        foreach (var h in method.GetCustomAttributes().Concat(owner.GetCustomAttributes())
                     .Concat(reader.GetAssemblyDefinition().GetCustomAttributes()))
        {
            var attr = reader.GetCustomAttribute(h);
            var ctor = Name(attr.Constructor);
            if (!ctor.StartsWith("System.Runtime.Versioning.", StringComparison.Ordinal) ||
                !ctor.Contains("OSPlatform", StringComparison.Ordinal)) continue;
            var blob = reader.GetBlobReader(attr.Value);
            if (blob.ReadUInt16() != 1) throw new BadImageFormatException();
            yield return ctor.Split("::")[0].Split('.')[^1] + "(" + blob.ReadSerializedString() + ")";
        }
    }

    public void Read()
    {
        int imports = 0;
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0 ||
                (method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL) continue;
            ScanCalls(handle, pe.GetMethodBody(method.RelativeVirtualAddress));
            Bodies++;
        }
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            var native = method.GetImport();
            if (!native.Module.IsNil)
            {
                imports++;
                var module = reader.GetModuleReference(native.Module);
                Import(handle, "ImplMap", reader.GetString(module.Name), reader.GetString(native.Name),
                    native.Attributes);
            }
            foreach (var attributeHandle in method.GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(attributeHandle);
                if (Name(attribute.Constructor) != "System.Runtime.InteropServices.LibraryImportAttribute::.ctor")
                    continue;
                var values = attribute.DecodeValue(types);
                var library = (string)values.FixedArguments[0].Value!;
                var entry = values.NamedArguments.FirstOrDefault(a => a.Name == "EntryPoint").Value as string;
                Import(handle, "LibraryImport", library, entry ?? reader.GetString(method.Name), 0);
            }
        }
        if (imports != reader.GetTableRowCount(TableIndex.ImplMap))
            throw new InvalidDataException("Unaccounted ImplMap record");
    }

    private int? SearchPath(MethodDefinition method)
    {
        // A method-level policy takes precedence over the assembly default.
        // No attribute is distinct from explicitly selecting LegacyBehavior (0).
        foreach (var h in method.GetCustomAttributes().Concat(reader.GetAssemblyDefinition().GetCustomAttributes()))
        {
            var attribute = reader.GetCustomAttribute(h);
            if (Name(attribute.Constructor) != "System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute::.ctor")
                continue;
            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1) throw new BadImageFormatException();
            return blob.ReadInt32();
        }
        return null;
    }

    private void Import(MethodDefinitionHandle handle, string kind, string library, string entry,
        MethodImportAttributes flags)
    {
        var def = reader.GetMethodDefinition(handle);
        Imports.Add(new
        {
            kind, library, entry, flags = (int)flags, attributes = flags.ToString(), searchPath = SearchPath(def),
            method = Name(handle), token = Token(handle), platforms = Platforms(handle).ToArray(),
            signature = TypeNames.Signature(def.DecodeSignature(types, null)),
            callers = Callers(handle).ToArray(),
            conditions = conditions.GetValueOrDefault(handle, [])
        });
    }

    // Keep evidence, not a claim of dominance. A caller may contain an OS
    // check for another operation, and IL reachability can change during AOT.
    private IEnumerable<object> Callers(MethodDefinitionHandle method)
    {
        if (!callers.TryGetValue(method, out var sites)) yield break;
        foreach (var (caller, offset) in sites)
        {
            var parents = new List<string>();
            if (callers.TryGetValue(caller, out var edges))
                foreach (var (parent, _) in edges.DistinctBy(e => e.caller))
                    if (conditions.TryGetValue(parent, out var branch))
                        parents.Add(Token(parent) + " " + Name(parent) + " " + string.Join(" ", branch));
            yield return new
            {
                method = Name(caller), token = Token(caller), offset, platforms = Platforms(caller).ToArray(),
                conditions = conditions.GetValueOrDefault(caller, []),
                parentConditions = parents
            };
        }
    }

    private static bool IsLookup(string name)
    {
        string method = name[(name.LastIndexOf("::", StringComparison.Ordinal) + 2)..];
        return method.Contains("GetProcAddress", StringComparison.Ordinal) ||
            method.Contains("LoadLibrary", StringComparison.Ordinal) ||
            method.Contains("GetModuleHandle", StringComparison.Ordinal) ||
            method.Contains("GetDelegateForFunctionPointer", StringComparison.Ordinal) ||
            method is "TryGetExport" or "GetExport" or "LdrGetProcedureAddress" ||
            name.StartsWith("System.Runtime.InteropServices.NativeLibrary::", StringComparison.Ordinal) ||
            name.Contains("::LoadUnmanagedDll", StringComparison.Ordinal);
    }

    private static bool IsCondition(string name) =>
        name.Contains("IsWindows", StringComparison.Ordinal) ||
        name.Contains("WindowsVersion", StringComparison.Ordinal) ||
        name.Contains("IsOSPlatform", StringComparison.Ordinal) ||
        name.Contains("IsOSVersionAtLeast", StringComparison.Ordinal) ||
        name.Contains("::get_OSVersion", StringComparison.Ordinal) ||
        name.Contains("::GetVersionEx", StringComparison.Ordinal) ||
        name.Contains("::RtlGetVersion", StringComparison.Ordinal) ||
        name.Contains("::get_IsSupported", StringComparison.Ordinal) ||
        name.Contains("PlatformNotSupported", StringComparison.Ordinal) ||
        name.Contains("::TryGetExport", StringComparison.Ordinal);

    // C# also emits "name"u8 as a field RVA, not an ldstr. Never infer a
    // length by reading across the declared static data field.
    private string? StaticText(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind != HandleKind.FieldDefinition) return null;
        var field = reader.GetFieldDefinition((FieldDefinitionHandle)h);
        int rva = field.GetRelativeVirtualAddress();
        if (rva == 0) return null;
        var signature = reader.GetBlobReader(field.Signature);
        if (signature.ReadSignatureHeader().Kind != SignatureKind.Field ||
            signature.ReadByte() != (byte)SignatureTypeKind.ValueType) return null;
        var type = signature.ReadTypeHandle();
        if (type.Kind != HandleKind.TypeDefinition) return null;
        int size = reader.GetTypeDefinition((TypeDefinitionHandle)type).GetLayout().Size;
        if (size is < 2 or > 512) return null;
        var bytes = pe.GetSectionData(rva).GetContent(0, size).AsSpan();
        if (bytes[^1] == 0) bytes = bytes[..^1];
        return bytes.ContainsAnyExceptInRange((byte)32, (byte)126) ? null : Encoding.ASCII.GetString(bytes);
    }

    private void ScanCalls(MethodDefinitionHandle caller, MethodBodyBlock body)
    {
        var il = body.GetILReader();
        var instructions = new List<(int offset, OpCode op, int value, string? reference)>();
        var checks = new List<string>();
        var lookups = new List<int>();
        while (il.RemainingBytes > 0)
        {
            int offset = il.Offset;
            ushort code = il.ReadByte();
            if (code == 0xfe) code = (ushort)(0xfe00 | il.ReadByte());
            var op = codes[code];
            int value = Operand(ref il, op.OperandType);
            string? reference = null;
            if (op.OperandType == OperandType.InlineMethod)
            {
                var callee = MetadataTokens.EntityHandle(value);
                if (callee.Kind == HandleKind.MethodSpecification)
                    callee = reader.GetMethodSpecification((MethodSpecificationHandle)callee).Method;
                if (callee.Kind == HandleKind.MethodDefinition)
                {
                    if (!callers.TryGetValue(callee, out var sites)) callers[callee] = sites = [];
                    sites.Add((caller, offset));
                }
                reference = Name(callee);
                if (IsLookup(reference)) lookups.Add(instructions.Count);
                if (IsCondition(reference))
                {
                    var constants = instructions.TakeLast(4)
                        .Where(i => i.op.Name!.StartsWith("ldc.i4", StringComparison.Ordinal))
                        .Select(i => i.op.OperandType == OperandType.InlineNone ? i.op.Name![7..] : i.value.ToString());
                    checks.Add($"IL_{offset:x4} {reference}({string.Join(',', constants)})");
                }
            }
            else if (op == OpCodes.Calli)
            {
                reference = "calli";
                lookups.Add(instructions.Count);
            }
            else if (op == OpCodes.Ldstr)
                reference = reader.GetUserString(MetadataTokens.UserStringHandle(value & 0x00ffffff));
            else if (op == OpCodes.Ldsflda)
                reference = StaticText(value);
            instructions.Add((offset, op, value, reference));
        }
        foreach (var region in body.ExceptionRegions)
            if (region.Kind == ExceptionRegionKind.Catch)
            {
                string type = TypeNames.Type(reader, region.CatchType);
                if (type.EndsWith("NotFoundException", StringComparison.Ordinal) ||
                    type.EndsWith("NotSupportedException", StringComparison.Ordinal))
                    checks.Add($"catch {type} IL_{region.TryOffset:x4}..{region.TryOffset + region.TryLength:x4}");
            }
        if (checks.Count > 0) conditions[caller] = checks.ToArray();
        foreach (int index in lookups)
        {
            var invocation = instructions[index];
            var before = instructions.Take(index).TakeLast(16).ToArray();
            var literals = before.Where(i => i.op == OpCodes.Ldstr || i.op == OpCodes.Ldsflda)
                .Where(i => !string.IsNullOrEmpty(i.reference)).Select(i => i.reference).ToArray();
            string? literal = index > 0 && instructions[index - 1].op == OpCodes.Ldstr
                ? instructions[index - 1].reference : null;
            // TryGetExport(IntPtr, string, out IntPtr) pushes the address of
            // its out argument last. Do not promote unrelated nearby strings.
            if (index >= 2 && invocation.reference == "System.Runtime.InteropServices.NativeLibrary::TryGetExport" &&
                instructions[index - 2].op == OpCodes.Ldstr &&
                instructions[index - 1].op.Name is "ldloca" or "ldloca.s" or "ldarga" or "ldarga.s")
                literal = instructions[index - 2].reference;
            Lookups.Add(new
            {
                method = Name(caller), token = Token(caller), invocation.offset, target = invocation.reference,
                literal, nearbyLiterals = literals, conditions = checks, platforms = Platforms(caller).ToArray(),
                context = instructions.Skip(Math.Max(0, index - 8)).Take(Math.Min(8, index) + 5)
                    .Select(i => $"IL_{i.offset:x4} {i.op.Name} " + (i.reference ??
                        (i.op.OperandType == OperandType.InlineNone ? "" : i.value.ToString())))
                    .ToArray()
            });
        }
    }

    private static int Operand(ref BlobReader il, OperandType type)
    {
        switch (type)
        {
            case OperandType.InlineNone: return 0;
            case OperandType.ShortInlineBrTarget:
            case OperandType.ShortInlineI: return il.ReadSByte();
            case OperandType.ShortInlineVar: return il.ReadByte();
            case OperandType.InlineVar: return il.ReadUInt16();
            case OperandType.InlineI8:
            case OperandType.InlineR: il.ReadInt64(); return 0;
            case OperandType.InlineSwitch:
                int count = il.ReadInt32();
                if (count < 0 || count > il.RemainingBytes / 4) throw new BadImageFormatException();
                il.Offset += count * 4;
                return count;
            case OperandType.InlineBrTarget:
            case OperandType.InlineField:
            case OperandType.InlineI:
            case OperandType.InlineMethod:
            case OperandType.InlineSig:
            case OperandType.InlineString:
            case OperandType.InlineTok:
            case OperandType.InlineType:
            case OperandType.ShortInlineR: return il.ReadInt32();
            default: throw new InvalidDataException(type.ToString());
        }
    }
}
