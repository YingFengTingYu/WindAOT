using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Dn2Cpp;

// Generate expected operands from Reflection.Emit independently of ILC's
// opcode table. Prefix every sample so relative branch bases are non-zero.
var codes = typeof(OpCodes).GetFields()
    .Where(f => f.FieldType == typeof(OpCode))
    .Select(f => (OpCode)f.GetValue(null)!)
    .ToDictionary(op => unchecked((ushort)op.Value));
int tested = 0, rejected = 0;
foreach (var op in Enum.GetValues<ILOpCode>())
{
    var info = codes[(ushort)op];
    using var bytes = new MemoryStream();
    using var writer = new BinaryWriter(bytes);
    writer.Write((byte)0);
    if (info.Size == 2) writer.Write((byte)0xfe);
    writer.Write((byte)op);
    if (op is ILOpCode.Break or ILOpCode.Jmp or ILOpCode.Cpobj or ILOpCode.Arglist)
    {
        writer.Write(0);
        Reject(bytes.ToArray());
        continue;
    }
    int token = 0;
    long operand = 0;
    double real = 0;
    int[]? targets = null;
    switch (info.OperandType)
    {
        case OperandType.InlineNone: break;
        case OperandType.ShortInlineI:
            operand = op == ILOpCode.Unaligned ? 4 : -98;
            writer.Write(unchecked((byte)operand));
            break;
        case OperandType.ShortInlineVar: writer.Write((byte)245); operand = 245; break;
        case OperandType.InlineVar: writer.Write((ushort)55000); operand = 55000; break;
        case OperandType.InlineI: writer.Write(int.MinValue); operand = int.MinValue; break;
        case OperandType.InlineI8: writer.Write(long.MinValue); operand = long.MinValue; break;
        case OperandType.ShortInlineR: writer.Write(-2.75f); real = -2.75; break;
        case OperandType.InlineR: writer.Write(double.Epsilon); real = double.Epsilon; break;
        case OperandType.ShortInlineBrTarget: writer.Write((sbyte)-3); operand = bytes.Length - 3; break;
        case OperandType.InlineBrTarget: writer.Write(-5); operand = bytes.Length - 5; break;
        case OperandType.InlineSwitch:
            writer.Write(3);
            writer.Write(-18);
            writer.Write(-17);
            writer.Write(0);
            targets = [0, 1, 18];
            break;
        case OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineType
            or OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok:
            writer.Write(token = 0x12345678);
            break;
        default: throw new Exception($"Unknown operand for {op}");
    }
    byte[] data = bytes.ToArray();
    var decoded = ILDecoder.Decode(ImmutableArray.Create(data));
    var actual = decoded[1];
    if (decoded.Count != 2 || actual.OpCode != op || actual.Offset != 1 || actual.NextOffset != data.Length
        || actual.Token != token || actual.Operand != operand || actual.FloatOperand != real
        || !(actual.SwitchTargets ?? []).SequenceEqual(targets ?? [])
        || ILDecoder.IsBranch(op) != (info.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget))
        throw new Exception($"Incorrect decoding of {op}");
    for (int end = 2; end < data.Length; end++) Reject(data[..end]);
    tested++;
}
Reject([0xfe]);
Reject([0xff]);
Reject([0xfe, 0x19, 1]);
Reject([0x45, 255, 255, 255, 255]);
Reject([0x45, 0, 0, 0, 64]);
CheckTypeNames();
CheckTypeAliases();
ModifiedAccessors.Check();
VersionedBindings.Check();
RuntimePackVersions.Check();
Console.WriteLine($"PASS {tested} opcodes, {rejected} invalid, unsupported or truncated encodings, reflection type names and accessor modifiers");

static void CheckTypeAliases()
{
    var fixture = new PersistedAssemblyBuilder(new AssemblyName("Aliases"), typeof(object).Assembly);
    var owner = fixture.DefineDynamicModule("Aliases").DefineType("Helpers", TypeAttributes.Abstract | TypeAttributes.Sealed);
    const MethodAttributes flags = MethodAttributes.Public | MethodAttributes.Static;
    // Roslyn can pad a long ldarg operand with two nops.
    var wide = owner.DefineMethod("Wide", flags, typeof(Type), Enumerable.Repeat(typeof(Type), 257).ToArray()).GetILGenerator();
    wide.Emit(OpCodes.Ldarg, (short)256);
    wide.Emit(OpCodes.Nop);
    wide.Emit(OpCodes.Nop);
    wide.Emit(OpCodes.Ret);
    // Same length and return signature, but GetType changes the value.
    var changed = owner.DefineMethod("Changed", flags, typeof(Type), [typeof(Type)]).GetILGenerator();
    changed.Emit(OpCodes.Ldarg_0);
    changed.Emit(OpCodes.Callvirt, typeof(object).GetMethod(nameof(object.GetType))!);
    changed.Emit(OpCodes.Ret);
    owner.CreateType();

    using var image = new MemoryStream();
    fixture.Save(image);
    image.Position = 0;
    using var pe = new PEReader(image);
    var reader = pe.GetMetadataReader();
    var summaries = new ReflectionSummarizer(reader, pe);
    int? Alias(string name) => summaries.Call(MetadataTokens.GetToken(reader.MethodDefinitions.Single(
        h => reader.StringComparer.Equals(reader.GetMethodDefinition(h).Name, name))))?.ReturnedTypeArgument;
    if (Alias("Wide") != 256 || Alias("Changed") != -1)
        throw new Exception("Lost a padded Type alias or inferred one through a call.");
}

static void CheckTypeNames()
{
    static ReflectionTypeName Parse(string s) =>
        ReflectionTypeName.Parse(s) ?? throw new Exception($"Unrecognized name {s}");

    var real = typeof(Dictionary<string, List<int[,]>>.KeyCollection);
    var name = Parse(real.AssemblyQualifiedName!);
    if (name.TopLevelName != "System.Collections.Generic.Dictionary`2" ||
        name.AssemblySimpleName != real.Assembly.GetName().Name ||
        name.NestedNames is not ["KeyCollection"] ||
        name.DefinitionName != real.GetGenericTypeDefinition().FullName ||
        name.GenericArguments is not [{ DefinitionName: "System.String" },
            { DefinitionName: "System.Collections.Generic.List`1", GenericArguments:
                [{ DefinitionName: "System.Int32", Modifiers: [2] }] }])
        throw new Exception("Lost a nested or qualified reflection type.");

    var item = Parse(@"N.A\+B+C\,D+E\[F\]*[][*][,,]&, Sample");
    if (item.TopLevelName != "N.A+B" || item.NestedNames is not ["C,D", "E[F]"] ||
        item.AssemblySimpleName != "Sample" ||
        item.Modifiers is not [ReflectionTypeName.Pointer, ReflectionTypeName.SZArray, 1, 3, ReflectionTypeName.ByRef])
        throw new Exception("Lost escaping or array rank.");

    var args = Parse("Pair`2[[A, First],[B, Second]], Owner");
    if (args.GenericArguments is not [{ AssemblySimpleName: "First" }, { AssemblySimpleName: "Second" }])
        throw new Exception("Generic argument scope leaked.");
    if (!name.IsAssemblyQualified || !args.IsAssemblyQualified || Parse("Plain").IsAssemblyQualified ||
        Parse("Pair`2[[A, First],B], Owner").IsAssemblyQualified ||
        Parse("Outer`1[[Inner`1[Item], InnerAssembly]], Owner").IsAssemblyQualified)
        throw new Exception("Type-name annotations require a scope on each generic argument.");

    var escaped = item.GetTypeDefinition();
    var definition = name.GetTypeDefinition();
    if (escaped.Modifiers.Length != 0 || escaped.AssemblySimpleName != "Sample" ||
        escaped.TopLevelName != "N.A+B" || escaped.NestedNames is not ["C,D", "E[F]"] ||
        definition.GenericArguments.Length != 0 || definition.DefinitionName != name.DefinitionName ||
        definition.AssemblySimpleName != name.AssemblySimpleName ||
        item.Modifiers.Length != 5 || name.GenericArguments.Length != 2)
        throw new Exception("DynamicDependency must preserve the scoped definition and leave the original intact.");
    foreach (var bad in new[] { "", "+", "X[", "X]", "T`1[[A, B]", "X,", "X\\", "T[,x]" })
        if (ReflectionTypeName.Parse(bad) != null) throw new Exception($"Accepted malformed name {bad}");
}

void Reject(byte[] bytes)
{
    var il = ImmutableArray.Create(bytes);
    if (ILDecoder.TryDecode(il) != null) throw new Exception($"Accepted {Convert.ToHexString(bytes)}");
    try { ILDecoder.Decode(il); }
    catch (Exception error) when (error is BadImageFormatException or NotSupportedException)
    {
        rejected++;
        return;
    }
    throw new Exception("Strict decode accepted an invalid operand.");
}
