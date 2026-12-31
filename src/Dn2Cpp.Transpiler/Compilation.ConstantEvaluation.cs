using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// The IL stack has widths, not signedness. Each opcode chooses how to read the bits.
internal readonly struct ConstValue
{
    internal readonly StackKind Kind;
    internal readonly long Bits;
    private readonly object? _data;
    internal string? Text => _data as string;
    internal InitialObject? Object => _data as InitialObject;
    internal InitialArray? Array => _data as InitialArray;
    internal InitialStruct? Struct => _data as InitialStruct;
    internal InitialMember? Member => _data as InitialMember;
    internal InitialIntegerSlot? IntegerSlot => _data as InitialIntegerSlot;
    internal FieldInfo? StaticByte => _data as FieldInfo;
    internal MethodInfo? MethodAddress => _data as MethodInfo;
    internal InitialFieldAddress? FieldAddress => _data as InitialFieldAddress;
    internal InitialIUnknownSlot? IUnknownSlot => _data as InitialIUnknownSlot?;
    internal InitialSpan? Span => _data as InitialSpan;
    internal InitialSpanSlot? SpanSlot => _data as InitialSpanSlot;
    internal InitialSpanItem? SpanItem => _data as InitialSpanItem;
    internal InitialStackMemory? Memory => _data as InitialStackMemory;
    internal InitialData? Data => _data as InitialData;
    internal bool IsNative => Kind == StackKind.Ptr && _data is null;

    private ConstValue(StackKind kind, long bits, object? data = null)
    {
        Kind = kind;
        Bits = bits;
        _data = data;
    }

    internal static ConstValue I4(long bits) => new(StackKind.I4, unchecked((int)bits));
    internal static ConstValue I8(long bits) => new(StackKind.I8, bits);
    internal static ConstValue String(string? text) => new(StackKind.Ref, 0, text);
    internal static ConstValue Reference(InitialObject instance) => new(StackKind.Ref, 0, instance);
    internal static ConstValue Native(long bits) => new(StackKind.Ptr, bits);
    internal static ConstValue RealLiteral(double value) => new(StackKind.R8, BitConverter.DoubleToInt64Bits(value));
    internal static ConstValue Real(double value) => double.IsFinite(value)
        ? RealLiteral(value)
        : throw new NotSupportedException("non-finite initial value");
    internal double Number => BitConverter.Int64BitsToDouble(Bits);
    internal static ConstValue Value(InitialStruct value) => new(StackKind.Struct, 0, value);
    internal static ConstValue Address(InitialStruct local) => new(StackKind.Ptr, 0, local);
    internal static ConstValue Address(InitialMember member) => new(StackKind.Ptr, 0, member);
    internal static ConstValue Address(InitialIntegerSlot slot) => new(StackKind.Ptr, 0, slot);
    internal static ConstValue Address(FieldInfo field) => new(StackKind.Ptr, 0, field);
    internal static ConstValue Address(MethodInfo method) => new(StackKind.Ptr, 0, method);
    internal static ConstValue Address(InitialFieldAddress address) => new(StackKind.Ptr, 0, address);
    internal static ConstValue Address(InitialIUnknownSlot slot) => new(StackKind.Ptr, 0, slot);
    internal static ConstValue Value(InitialSpan view) => new(StackKind.Struct, 0, view);
    internal static ConstValue Local(InitialSpanSlot slot) => new(StackKind.Struct, 0, slot);
    internal static ConstValue Address(InitialSpanSlot slot) => new(StackKind.Ptr, 0, slot);
    internal static ConstValue Address(InitialSpanItem item) => new(StackKind.Ptr, 0, item);
    internal static ConstValue Address(InitialStackMemory memory) => new(StackKind.Ptr, 0, memory);
    internal static ConstValue Address(InitialData data) => new(StackKind.Ptr, 0, data);
    internal static ConstValue Value(InitialData data) => new(StackKind.Struct, 0, data);
    internal ulong Unsigned => Kind == StackKind.I4 ? unchecked((uint)Bits) : unchecked((ulong)Bits);
    internal bool IsTrue => Kind switch
    {
        StackKind.Ref => _data is not null,
        StackKind.Ptr or StackKind.Struct or StackKind.R8 => throw new NotSupportedException("unsupported branch operand"),
        _ => Bits != 0,
    };
}

internal sealed partial class Compilation
{
    internal static bool TryReadConstLiteral(Module module, Instruction insn, out ConstValue value)
    {
        switch (insn.OpCode)
        {
            case >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8:
                value = ConstValue.I4((int)insn.OpCode - (int)ILOpCode.Ldc_i4_0);
                break;
            case ILOpCode.Ldc_i4_s or ILOpCode.Ldc_i4:
                value = ConstValue.I4(insn.Operand);
                break;
            case ILOpCode.Ldc_i8:
                value = ConstValue.I8(insn.Operand);
                break;
            case ILOpCode.Ldstr:
                value = ConstValue.String(module.Reader.GetUserString(SRME.UserStringHandle(insn.Token)));
                break;
            case ILOpCode.Ldnull:
                value = ConstValue.String(null);
                break;
            default:
                value = default;
                return false;
        }
        return true;
    }

    internal static bool TryConvertConstant(ILOpCode op, ConstValue input, out ConstValue value)
    {
        value = default;
        if (input.Kind is not (StackKind.I4 or StackKind.I8))
            return false;
        long bits = input.Bits;
        switch (op)
        {
            case ILOpCode.Conv_i1: value = ConstValue.I4(unchecked((sbyte)bits)); break;
            case ILOpCode.Conv_u1: value = ConstValue.I4(unchecked((byte)bits)); break;
            case ILOpCode.Conv_i2: value = ConstValue.I4(unchecked((short)bits)); break;
            case ILOpCode.Conv_u2: value = ConstValue.I4(unchecked((ushort)bits)); break;
            case ILOpCode.Conv_i4 or ILOpCode.Conv_u4: value = ConstValue.I4(bits); break;
            case ILOpCode.Conv_i8: value = ConstValue.I8(bits); break;
            case ILOpCode.Conv_u8: value = ConstValue.I8(unchecked((long)input.Unsigned)); break;
            default: return false;
        }
        return true;
    }

    internal bool TryEvaluateConstant(MethodInfo callee, ConstValue[] args, out ConstValue result, out string reason)
    {
        var evaluator = new ConstantEvaluator(this);
        try
        {
            result = evaluator.Execute(callee, args, 0);
        }
        catch (NotSupportedException e) when (!IsMustEscape(e))
        {
            result = default;
            reason = e.Message;
            return false;
        }
        // Only a successful evaluation replaces the normal reachability scan. Contract
        // errors must still escape even when the caller permits a runtime fallback.
        NoteFoldedMethodUse(callee);
        if (evaluator.Helpers is { } helpers)
            foreach (var method in helpers)
                NoteFoldedMethodUse(method);
        reason = "";
        return true;
    }

    // Never load or invoke input assemblies on the host. Only the executed path needs to
    // stay within this subset, so a guard can leave a runtime-only path in a ConstExpr.
    private sealed partial class ConstantEvaluator(Compilation compilation, MethodInfo? initializer = null,
        Dictionary<MethodInfo, ConstantEvaluator?>? dependencies = null)
    {
        // One budget per call site, shared by all helper calls. Charge frame and decode
        // costs as well as instructions so a short loop cannot allocate unbounded frames.
        private int _remaining = initializer is null ? 1_000_000 : 100_000;
        private readonly Dictionary<(Module, int), ConstValue> _strings = new();
        private HashSet<MethodInfo>? _seenHelpers;
        internal List<MethodInfo>? Helpers { get; private set; }

        private void Spend(int amount)
        {
            if (amount > _remaining)
                throw new NotSupportedException("constant evaluation exceeded its instruction budget");
            _remaining -= amount;
        }

        private MethodBodyBlock CheckMethod(MethodInfo method, bool instance, bool resolvedCall)
        {
            var owner = method.DeclaringClass;
            if (owner.StaticPublicationGuard is not null && compilation.IsInitializerTrigger(method))
                RequireCallbackPublication();
            bool generic = method.Context.MethodArgs.Length != 0;
            if (method.IsStatic == instance || (method.IsVirtual && !resolvedCall)
                || method.Name == ".cctor" && method != initializer || method.Rva == 0
                || generic && (initializer is null || instance) || (owner.GenericArity != 0 && method != initializer)
                || method.Signature.Header.RawValue != (instance ? 0x20 : generic ? 0x10 : 0) || method.IsRuntimeAsync
                || method.IsSynchronized || method.IsUnmanagedCallersOnly)
                throw new NotSupportedException("expected a supported ordinary IL method");
            if (compilation._conditionalInitializers?.ContainsKey(owner) == true && compilation.IsInitializerTrigger(method))
                throw new NotSupportedException("initializer depends on pending field writes");
            if (compilation.BodyEntryInitializer(method) is { } trigger && trigger != initializer
                && !(initializer is not null && IsAddressHelper(method)
                    && (trigger.DeclaringClass.PreinitializedFields is not null
                        || dependencies!.TryGetValue(trigger, out var ready) && ready is not null)))
                throw new NotSupportedException($"calling {owner.FullName}.{method.Name} triggers a type initializer");
            if (method.InlineCppBody is not null || method.IsObfuscationTarget || method.FeatureGuardValue is not null
                || owner.IntrinsicCppName is not null || owner.IsIntrinsicType
                || compilation.IsBoundedMethod(owner.FullName, method.Name) || compilation.LowersBackendCall(method)
                || compilation.RefusesBackendCall(method) || compilation._backend?.ShouldSkipMethodBody(owner, method) == true
                || CoreIntrinsics.TryFindCallableRow(method, owner.FullName, out _, out _, out _))
                throw new NotSupportedException($"the IL body of {owner.FullName}.{method.Name} is replaced at runtime");
            var body = method.GetBody();
            // TypePreinit can follow a non-throwing path through a try/catch.
            // A finally must run even if no instruction throws. Never skip it.
            if (!body.ExceptionRegions.IsEmpty && (initializer is null
                || body.ExceptionRegions.Any(r => r.Kind != ExceptionRegionKind.Catch)))
                throw new NotSupportedException("unsupported exception region in constant evaluation");
            return body;
        }

        private static ConstValue Store(PrimitiveTypeCode type, ConstValue value, bool temporary = false)
        {
            if (value.Kind == StackKind.I4)
            {
                switch (type)
                {
                    case PrimitiveTypeCode.Boolean or PrimitiveTypeCode.Byte:
                        return ConstValue.I4(unchecked((byte)value.Bits));
                    case PrimitiveTypeCode.SByte: return ConstValue.I4(unchecked((sbyte)value.Bits));
                    case PrimitiveTypeCode.Int16: return ConstValue.I4(unchecked((short)value.Bits));
                    case PrimitiveTypeCode.Char or PrimitiveTypeCode.UInt16:
                        return ConstValue.I4(unchecked((ushort)value.Bits));
                    case PrimitiveTypeCode.Int32 or PrimitiveTypeCode.UInt32: return value;
                }
            }
            if (value.Kind == StackKind.R8 && type is PrimitiveTypeCode.Single or PrimitiveTypeCode.Double)
            {
                // Non-finite literals can flow through arguments, returns and locals
                // to a comparison. Don't commit NaN payloads to static storage.
                if (temporary && !double.IsFinite(value.Number))
                    return value;
                return ConstValue.Real(type == PrimitiveTypeCode.Single ? (float)value.Number : value.Number);
            }
            if (value.Kind == StackKind.I8 && type is PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64
                || value.Kind == StackKind.Ref && value.Object is null && type == PrimitiveTypeCode.String
                || value.IsNative
                    && type is PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr)
                return value;
            throw new NotSupportedException("expected a fixed-width integer or string of the declared type");
        }

        private ConstValue[] CreateLocals(Module module, MethodBodyBlock body, out PrimitiveTypeCode[] types,
            out TypeDesc?[]? typedLocals)
        {
            types = Array.Empty<PrimitiveTypeCode>();
            typedLocals = null;
            if (body.LocalSignature.IsNil)
                return Array.Empty<ConstValue>();
            // Read supported local types directly. Recognizing Span<T> here
            // never instantiates arbitrary generic locals.
            var signature = module.Reader.GetStandaloneSignature(body.LocalSignature);
            var blob = module.Reader.GetBlobReader(signature.Signature);
            if (!body.LocalVariablesInitialized || blob.ReadSignatureHeader().Kind != SignatureKind.LocalVariables)
                throw new NotSupportedException("constant evaluation requires initialized locals");
            int count = blob.ReadCompressedInteger();
            if ((uint)count > 1024 || count > blob.RemainingBytes)
                throw new NotSupportedException("expected a bounded set of locals");
            Spend(count);
            types = new PrimitiveTypeCode[count];
            var locals = new ConstValue[count];
            for (int i = 0; i < count; i++)
            {
                types[i] = (PrimitiveTypeCode)blob.ReadByte();
                if (initializer is not null && (byte)types[i] == 0x11) // ELEMENT_TYPE_VALUETYPE
                    locals[i] = ConstValue.Value(new InitialStruct(ValueElement(module, blob.ReadTypeHandle(), allowTable: true).Class!));
                else if (initializer is not null && (byte)types[i] == 0x15) // ELEMENT_TYPE_GENERICINST
                    locals[i] = ConstValue.Local(new InitialSpanSlot(ReadSpanType(module, ref blob)
                        ?? throw new NotSupportedException("unsupported generic local")));
                else if (initializer is not null && (byte)types[i] == 0x10 && blob.ReadByte() == 0x11) // BYREF VALUETYPE
                    (typedLocals ??= new TypeDesc?[count])[i] = TypeDesc.MakeByRef(ValueElement(module, blob.ReadTypeHandle()));
                else if (initializer is not null && (byte)types[i] == 0x1D) // ELEMENT_TYPE_SZARRAY
                {
                    var primitive = (PrimitiveTypeCode)blob.ReadByte();
                    if (primitive is < PrimitiveTypeCode.Boolean or > PrimitiveTypeCode.UInt64)
                        throw new NotSupportedException("unsupported array local");
                    (typedLocals ??= new TypeDesc?[count])[i] = TypeDesc.MakeSZArray(TypeDesc.MakePrimitive(primitive));
                }
                else
                    locals[i] = types[i] switch
                    {
                        PrimitiveTypeCode.String => ConstValue.String(null),
                        PrimitiveTypeCode.Object when initializer is not null => ConstValue.String(null),
                        PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => ConstValue.I8(0),
                        PrimitiveTypeCode.Single or PrimitiveTypeCode.Double when initializer is not null => ConstValue.Real(0),
                        _ => Store(types[i], ConstValue.I4(0)),
                    };
            }
            if (blob.RemainingBytes != 0)
                throw new NotSupportedException("unsupported local signature");
            return locals;
        }

        internal ConstValue Execute(MethodInfo method, ConstValue[] args, int depth,
            InitialInstance? receiver = null, bool resolvedCall = false)
        {
            if (depth >= 32)
                throw new NotSupportedException("constant evaluation exceeded its call depth limit");
            bool valueMethod = initializer is not null && !method.IsStatic && method.DeclaringClass.IsValueType;
            bool objectMethod = initializer is not null && !method.IsStatic && receiver is null
                && args.Length > 0 && args[0].Object is InitialInstance instance && instance.Type == method.DeclaringClass;
            var body = CheckMethod(method, receiver is not null || valueMethod || objectMethod, resolvedCall);
            var module = method.Module;
            var signature = method.Signature;
            bool refResult = initializer is not null
                && (signature.ReturnType.Kind is TypeKind.ByRef or TypeKind.SZArray || IsReadOnlySpan(signature.ReturnType)
                    || IsFunctionTableResult(module, signature.ReturnType));
            var resultType = refResult ? default : ScalarType(signature.ReturnType);
            int firstArg = method.IsStatic ? 0 : 1;
            bool baseCalled = false;
            if (args.Length != signature.ParameterTypes.Length + firstArg
                || !refResult && resultType is (< PrimitiveTypeCode.Boolean or > PrimitiveTypeCode.UInt64)
                    && !(initializer is not null && resultType is (PrimitiveTypeCode.String or PrimitiveTypeCode.Single
                        or PrimitiveTypeCode.Double or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr or PrimitiveTypeCode.Void)))
                throw new NotSupportedException("expected constant arguments and a fixed-width integer result");
            Spend(body.GetILReader().Length);
            Spend(body.MaxStack + args.Length);
            if (valueMethod)
                StructReference(method.DeclaringClass, args[0], allowLocal: resolvedCall);
            for (int i = firstArg; i < args.Length; i++)
            {
                var type = signature.ParameterTypes[i - firstArg];
                args[i] = StoreCallValue(type, args[i], allowLocal: method.Context.MethodArgs.Length != 0);
            }
            var locals = CreateLocals(module, body, out var types, out var typedLocals);
            var code = ILDecoder.TryDecode(body.GetILBytes()!.ToImmutableArrayCompat())
                ?? throw new NotSupportedException("unsupported IL encoding in constant method");
            var index = ILDecoder.IndexByOffset(code);
            var stack = new ConstValue[body.MaxStack];
            int top = 0;
            void Push(ConstValue value)
            {
                if (top == stack.Length)
                    throw new NotSupportedException("constant evaluation stack overflow");
                stack[top++] = value;
            }
            ConstValue Pop() => top > 0 ? stack[--top] : throw new NotSupportedException("missing constant operand");
            int Target(int offset) => index.TryGetValue(offset, out int target)
                ? target : throw new NotSupportedException("invalid constant branch target");

            int pc = 0;
            while (pc < code.Count)
            {
                Spend(1);
                var insn = code[pc++];
                var op = ILDecoder.CanonicalBranch(insn.OpCode);
                if (objectMethod && op is (ILOpCode.Stsfld or ILOpCode.Stfld or ILOpCode.Ldsflda or ILOpCode.Ldflda
                    or ILOpCode.Starg or ILOpCode.Starg_s or ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Constrained))
                    throw new NotSupportedException("expected a non-mutating instance helper");
                if (initializer is not null && module != initializer.Module
                    && op is ILOpCode.Stsfld or ILOpCode.Ldsfld or ILOpCode.Ldsflda)
                    throw new NotSupportedException("unsupported cross-module static field access");
                if (receiver is not null && op is (ILOpCode.Stsfld or ILOpCode.Ldsfld or ILOpCode.Newobj or ILOpCode.Newarr
                    or ILOpCode.Starg or ILOpCode.Starg_s))
                    throw new NotSupportedException("unsupported constructor operation");
                if (receiver is null && !objectMethod && initializer is not null && pc < code.Count && code[pc].OpCode == ILOpCode.Stsfld
                    && TryStoreCapability(method, insn, code[pc]))
                    pc++;
                else if (op == ILOpCode.Ldstr && _strings.TryGetValue((module, insn.Token), out var cached))
                    Push(cached);
                else if (TryReadConstLiteral(module, insn, out var literal))
                {
                    if (op == ILOpCode.Ldstr)
                        _strings.Add((module, insn.Token), literal);
                    Push(literal);
                }
                else if (ILDecoder.LocalIndex(insn) is int local)
                {
                    if ((uint)local >= (uint)locals.Length)
                        throw new NotSupportedException("invalid local index in constant method");
                    if (locals[local].SpanSlot is { } slot)
                    {
                        if (op is ILOpCode.Ldloca or ILOpCode.Ldloca_s)
                            Push(ConstValue.Address(slot));
                        else if (ILDecoder.IsStoreLocal(op))
                        {
                            if (Pop().Span is not { } view || view.Type != slot.Type)
                                throw new NotSupportedException("expected a span of the declared element type");
                            slot.Value = view;
                        }
                        else
                            Push(ConstValue.Value(slot.Value ?? throw new NotSupportedException("unassigned span local")));
                    }
                    else if (typedLocals?[local] is { } expected)
                    {
                        if (op is ILOpCode.Ldloca or ILOpCode.Ldloca_s)
                            throw new NotSupportedException("address of reference local");
                        if (ILDecoder.IsStoreLocal(op))
                            locals[local] = StoreCallValue(expected, Pop());
                        else
                            Push(StoreCallValue(expected, locals[local]));
                    }
                    else if (initializer is not null && op is (ILOpCode.Ldloca or ILOpCode.Ldloca_s)
                        && types[local] is >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64)
                        Push(ConstValue.Address(new InitialIntegerSlot(types[local], locals, local)));
                    else if (op is ILOpCode.Ldloca or ILOpCode.Ldloca_s)
                        Push(ConstValue.Address(locals[local].Struct
                            ?? throw new NotSupportedException("unsupported local address")));
                    else if (ILDecoder.IsStoreLocal(op))
                    {
                        var input = Pop();
                        locals[local] = initializer is not null && types[local] == PrimitiveTypeCode.Object
                            && input.Kind == StackKind.Ref ? input : Store(types[local], input, temporary: true);
                    }
                    else if (locals[local].Struct is { } item)
                        Push(CopyValue(item));
                    else
                        Push(locals[local]);
                }
                else if (op is >= ILOpCode.Ldarg_0 and <= ILOpCode.Ldarg_3
                    or ILOpCode.Ldarg or ILOpCode.Ldarg_s or ILOpCode.Starg or ILOpCode.Starg_s)
                {
                    int arg = op <= ILOpCode.Ldarg_3 ? (int)op - (int)ILOpCode.Ldarg_0 : (int)insn.Operand;
                    if ((uint)arg >= (uint)args.Length)
                        throw new NotSupportedException("invalid argument index in constant method");
                    if (op is ILOpCode.Starg or ILOpCode.Starg_s)
                    {
                        if (arg < firstArg)
                            throw new NotSupportedException("cannot change the receiver");
                        args[arg] = StoreCallValue(signature.ParameterTypes[arg - firstArg], Pop());
                    }
                    else
                        Push(args[arg]);
                }
                else if (top > 0 && TryConvertConstant(op, stack[top - 1], out var converted))
                    stack[top - 1] = converted;
                else switch (op)
                {
                    case ILOpCode.Nop: break;
                    case ILOpCode.Ldarga or ILOpCode.Ldarga_s when initializer is not null:
                        int arg = (int)insn.Operand;
                        if (arg < firstArg || arg >= args.Length
                            || signature.ParameterTypes[arg - firstArg] is not { Kind: TypeKind.Primitive,
                                Primitive: >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64 } parameter)
                            throw new NotSupportedException("unsupported argument address");
                        Push(ConstValue.Address(new InitialIntegerSlot(parameter.Primitive, args, arg)));
                        break;
                    case ILOpCode.Stsfld when initializer is not null:
                        StoreStatic(insn, Pop());
                        break;
                    case ILOpCode.Ldsfld when initializer is not null:
                        Push(LoadStatic(insn, depth));
                        break;
                    case ILOpCode.Ldsflda when initializer is not null && receiver is null:
                        Push(AddressRva(method, insn) ?? AddressStatic(insn, depth));
                        break;
                    case ILOpCode.Initblk when initializer is not null:
                        FillStaticByte(stack, ref top);
                        break;
                    case ILOpCode.Ldobj when initializer is not null && receiver is null:
                        var location = Pop();
                        Push(location.FieldAddress is { Native: true } readAddress
                            ? LoadTable(method, insn, readAddress, depth) : LoadPayload(method, insn, location));
                        break;
                    case ILOpCode.Stobj when initializer is not null && receiver is null:
                        var contents = Pop();
                        StoreTable(method, insn, Pop(), contents);
                        break;
                    case ILOpCode.Ceq when initializer is not null && top >= 2
                        && stack[top - 2].FieldAddress is { Native: true } first
                        && stack[top - 1].FieldAddress is { Native: true } second:
                        top -= 2;
                        Push(ConstValue.I4(first.Field == second.Field ? 1 : 0));
                        break;
                    case ILOpCode.Ldfld when initializer is not null:
                        Push(ReadInstanceField(StructField(module, insn, Pop())));
                        break;
                    case ILOpCode.Ldflda when initializer is not null:
                        var container = Pop();
                        Push(ConstValue.Address(StructField(module, insn, container.FieldAddress is { Native: true } native
                            ? WritableTable(native) : container)));
                        break;
                    case ILOpCode.Ldind_i1 or ILOpCode.Ldind_u1 or ILOpCode.Ldind_i2 or ILOpCode.Ldind_u2
                        or ILOpCode.Ldind_i4 or ILOpCode.Ldind_u4 or ILOpCode.Ldind_i8
                        or ILOpCode.Ldind_r4 or ILOpCode.Ldind_r8 when initializer is not null:
                        var source = Pop();
                        Push(source.SpanItem is { } read ? LoadSpanItem(read, op)
                            : source.IntegerSlot is { } slot ? LoadInteger(slot, op)
                            : ReadInstanceField(IndirectField(source, op)));
                        break;
                    case ILOpCode.Stind_i1 or ILOpCode.Stind_i2 or ILOpCode.Stind_i4 or ILOpCode.Stind_i8
                        or ILOpCode.Stind_r4 or ILOpCode.Stind_r8 when initializer is not null:
                        var indirect = Pop();
                        var destination = Pop();
                        if (destination.SpanItem is { } write)
                            StoreSpanItem(module, write, insn, indirect);
                        else
                            StoreInstanceField(IndirectField(destination, op), indirect);
                        break;
                    case ILOpCode.Ldc_r4 or ILOpCode.Ldc_r8 when initializer is not null:
                        Push(ConstValue.RealLiteral(insn.FloatOperand));
                        break;
                    case ILOpCode.Conv_i or ILOpCode.Conv_u or ILOpCode.Conv_r4 or ILOpCode.Conv_r8
                        or ILOpCode.Conv_i1 or ILOpCode.Conv_i2 or ILOpCode.Conv_i4 or ILOpCode.Conv_i8
                        or ILOpCode.Conv_u1 or ILOpCode.Conv_u2 or ILOpCode.Conv_u4 or ILOpCode.Conv_u8
                        when initializer is not null:
                        Push(ConvertInitializer(op, Pop()));
                        break;
                    case ILOpCode.Newarr when initializer is not null:
                        Push(NewArray(method, insn, Pop()));
                        break;
                    case ILOpCode.Localloc when initializer is not null && receiver is null && top == 1:
                        Push(AllocateStack(Pop()));
                        break;
                    case ILOpCode.Newobj when initializer is not null:
                        Push(SpanCall(method, insn, stack, ref top) ?? NewObject(method, insn, stack, ref top, depth));
                        break;
                    case ILOpCode.Ldftn when initializer is not null && receiver is null
                        && pc < code.Count && code[pc].OpCode == ILOpCode.Newobj:
                        Push(NewDelegate(method, insn, code[pc++], Pop()));
                        break;
                    case ILOpCode.Ldftn when initializer is not null && receiver is null:
                        Push(LoadFunction(module, insn));
                        break;
                    case ILOpCode.Ldtoken when initializer is not null && pc < code.Count && code[pc].OpCode == ILOpCode.Call:
                        if (SRME.EntityHandle(insn.Token).Kind is HandleKind.TypeDefinition
                            or HandleKind.TypeReference or HandleKind.TypeSpecification)
                            Push(TypeFromHandle(method, insn, code[pc++]));
                        else if (SRME.EntityHandle(code[pc].Token).Kind == HandleKind.MethodSpecification)
                            Push(RvaSpan(method, insn, code[pc++]));
                        else
                            InitializeArray(method, insn, code[pc++], Pop());
                        break;
                    case ILOpCode.Ldlen when initializer is not null && pc < code.Count && code[pc].OpCode == ILOpCode.Conv_i4:
                        Push(ConstValue.I4(Pop().Array?.Bits.Length
                            ?? throw new NotSupportedException("expected an array")));
                        pc++;
                        break;
                    case ILOpCode.Initobj when initializer is not null:
                        var initialized = Pop();
                        if (initialized.Member is { } cleared)
                            ClearFunctionSlot(method, insn, cleared);
                        else
                            AddressedLocal(module, initialized, insn).Fields.Clear();
                        break;
                    case ILOpCode.Stfld when initializer is not null:
                        var fieldValue = Pop();
                        var address = Pop();
                        if (receiver is not null && address.Object == receiver)
                            StoreObjectField(receiver, insn, fieldValue);
                        else if (address.Member is { } entry)
                            StoreEntryField(method, insn, entry, fieldValue);
                        else
                            StoreInstanceField(StructField(module, insn, address), fieldValue);
                        break;
                    case ILOpCode.Ldelem_i1 or ILOpCode.Ldelem_u1 or ILOpCode.Ldelem_i2 or ILOpCode.Ldelem_u2
                        or ILOpCode.Ldelem_i4 or ILOpCode.Ldelem_u4 or ILOpCode.Ldelem_i8 when initializer is not null:
                        var offset = Pop();
                        Push(LoadElement(op, Pop(), offset));
                        break;
                    case ILOpCode.Stelem_i or ILOpCode.Stelem_i1 or ILOpCode.Stelem_i2
                        or ILOpCode.Stelem_i4 or ILOpCode.Stelem_i8 or ILOpCode.Stelem when initializer is not null:
                        var value = Pop();
                        var subscript = Pop();
                        StoreElement(module, insn, Pop(), subscript, value);
                        break;
                    case ILOpCode.Pop: Pop(); break;
                    case ILOpCode.Dup:
                        var copy = Pop();
                        Push(copy);
                        Push(copy);
                        break;
                    case ILOpCode.Br:
                        pc = Target((int)insn.Operand);
                        break;
                    case ILOpCode.Leave or ILOpCode.Leave_s when initializer is not null:
                        top = 0;
                        pc = Target((int)insn.Operand);
                        break;
                    case ILOpCode.Brtrue or ILOpCode.Brfalse:
                        if (Pop().IsTrue == (op == ILOpCode.Brtrue))
                            pc = Target((int)insn.Operand);
                        break;
                    case ILOpCode.Switch:
                        var branch = Pop();
                        if (branch.Kind != StackKind.I4)
                            throw new NotSupportedException("expected an integer switch operand");
                        if ((uint)branch.Bits < (uint)insn.SwitchTargets!.Length)
                            pc = Target(insn.SwitchTargets[(int)branch.Bits]);
                        break;
                    case ILOpCode.Not or ILOpCode.Neg:
                        var operand = Pop();
                        if (operand.Kind is not (StackKind.I4 or StackKind.I8))
                            throw new NotSupportedException("expected an integer operand");
                        // The native self-host wraps addition even when signed negation would overflow.
                        long bits = op == ILOpCode.Not ? ~operand.Bits : unchecked(~operand.Bits + 1);
                        Push(operand.Kind == StackKind.I4 ? ConstValue.I4(bits) : ConstValue.I8(bits));
                        break;
                    case ILOpCode.Constrained when initializer is not null && receiver is null
                        && pc < code.Count && code[pc].OpCode is ILOpCode.Call or ILOpCode.Callvirt:
                        var direct = ResolveConstrainedCall(method, insn, code[pc++]);
                        if (InvokeHelper(direct, stack, ref top, depth, resolvedCall: true) is { } directResult)
                            Push(directResult);
                        break;
                    case ILOpCode.Call or ILOpCode.Callvirt when receiver is not null:
                        if (op != ILOpCode.Call || baseCalled || !IsObjectConstructor(module, insn)
                            || Pop().Object != receiver)
                            throw new NotSupportedException("expected a direct System.Object constructor call");
                        baseCalled = true;
                        break;
                    case ILOpCode.Call or ILOpCode.Callvirt:
                        if (Call(method, insn, stack, ref top, depth) is { } callResult)
                            Push(callResult);
                        break;
                    case ILOpCode.Ret:
                        if (receiver is not null)
                        {
                            if (top != 0 || !baseCalled)
                                throw new NotSupportedException("invalid constructor return");
                            return default;
                        }
                        if (signature.ReturnType.IsVoid && top == 0)
                            return default;
                        if (top != 1)
                            throw new NotSupportedException("expected one constant result");
                        return StoreCallValue(signature.ReturnType, Pop());
                    default:
                        if (top < 2)
                            throw new NotSupportedException($"unsupported instruction {op} at IL_{insn.Offset:X4}");
                        var right = Pop();
                        var left = Pop();
                        // TypePreinit compares reference identity for ceq. Its
                        // two-operand conditional branches only accept numbers.
                        bool references = initializer is not null && left.Kind == StackKind.Ref && right.Kind == StackKind.Ref;
                        if (references && op is ILOpCode.Beq or ILOpCode.Bne_un)
                            throw new NotSupportedException("unsupported reference comparison branch");
                        var result = references && op == ILOpCode.Ceq
                            ? ConstValue.I4(left.Text == right.Text && left.Object == right.Object ? 1 : 0)
                            : Binary(op, left, right);
                        if (!ILDecoder.IsBranch(op))
                            Push(result);
                        else if (result.IsTrue)
                            pc = Target((int)insn.Operand);
                        break;
                }
            }
            throw new NotSupportedException("constant method did not return a value");
        }

        private static ConstValue ConvertInitializer(ILOpCode op, ConstValue input)
        {
            if (op is ILOpCode.Conv_i or ILOpCode.Conv_u && (input.IsNative || input.IntegerSlot is not null
                || input.Member is { Field.Type.IsFunctionPointer: true, Value.Storage: not null }))
                return input;
            if (input.IsNative)
            {
                // Native constants hold the wide bits. The emitted uintptr_t
                // cast supplies the narrow bits on a 32-bit target. A subsequent
                // conversion to a fixed type must agree at both widths.
                var wide = ConvertInitializer(op, ConstValue.I8(input.Bits));
                var narrow = ConvertInitializer(op, ConstValue.I4(input.Bits));
                return wide.Bits == narrow.Bits ? wide
                    : throw new NotSupportedException("pointer-width-dependent conversion");
            }
            if (input.Kind is StackKind.I4 or StackKind.I8)
            {
                if (TryConvertConstant(op, input, out var value))
                    return value;
                return op switch
                {
                    ILOpCode.Conv_i => ConstValue.Native(input.Bits),
                    ILOpCode.Conv_u => ConstValue.Native(unchecked((long)input.Unsigned)),
                    ILOpCode.Conv_r4 => ConstValue.Real((float)input.Bits),
                    ILOpCode.Conv_r8 => ConstValue.Real(input.Bits),
                    _ => throw new NotSupportedException("unsupported integer conversion"),
                };
            }
            if (input.Kind != StackKind.R8)
                throw new NotSupportedException("expected a numeric conversion operand");

            double number = input.Number;
            if (!double.IsFinite(number))
                return op is ILOpCode.Conv_r4 or ILOpCode.Conv_r8 ? input
                    : throw new NotSupportedException("non-finite integer conversion");
            // Unchecked floating conversions saturate at the destination width.
            return op switch
            {
                ILOpCode.Conv_i1 => ConstValue.I4(sbyte.CreateSaturating(number)),
                ILOpCode.Conv_u1 => ConstValue.I4(byte.CreateSaturating(number)),
                ILOpCode.Conv_i2 => ConstValue.I4(short.CreateSaturating(number)),
                ILOpCode.Conv_u2 => ConstValue.I4(ushort.CreateSaturating(number)),
                ILOpCode.Conv_i4 => ConstValue.I4(int.CreateSaturating(number)),
                ILOpCode.Conv_u4 => ConstValue.I4(uint.CreateSaturating(number)),
                ILOpCode.Conv_i8 => ConstValue.I8(long.CreateSaturating(number)),
                ILOpCode.Conv_u8 => ConstValue.I8(unchecked((long)ulong.CreateSaturating(number))),
                ILOpCode.Conv_r4 => ConstValue.Real((float)number),
                ILOpCode.Conv_r8 => input,
                ILOpCode.Conv_i when unchecked((int)long.CreateSaturating(number)) == int.CreateSaturating(number)
                    => ConstValue.Native(long.CreateSaturating(number)),
                ILOpCode.Conv_u when unchecked((uint)ulong.CreateSaturating(number)) == uint.CreateSaturating(number)
                    => ConstValue.Native(unchecked((long)ulong.CreateSaturating(number))),
                _ => throw new NotSupportedException("unsupported or pointer-width-dependent floating conversion"),
            };
        }

        private ConstValue? Call(MethodInfo caller, Instruction insn, ConstValue[] stack, ref int top, int depth)
        {
            var module = caller.Module;
            var handle = SRME.EntityHandle(insn.Token);
            if (initializer is not null && insn.OpCode == ILOpCode.Call && handle.Kind == HandleKind.MethodSpecification
                && top > 0 && TablePointer(caller, handle, stack[top - 1]) is { } pointer)
            {
                top--;
                return pointer;
            }
            if (initializer is not null && insn.OpCode == ILOpCode.Call && handle.Kind == HandleKind.MethodSpecification
                && top > 0 && (stack[top - 1].Span?.Rva is not null || stack[top - 1].SpanItem?.View.Rva is not null))
                return DataReference(caller, insn, stack[--top]);
            if (handle.Kind == HandleKind.MemberReference)
            {
                var member = module.Reader.GetMemberReference((MemberReferenceHandle)handle);
                if (initializer is not null && insn.OpCode == ILOpCode.Call && top >= 3
                    && stack[top - 3].Member is { Field.Type.IsFunctionPointer: true }
                    && module.Reader.StringComparer.Equals(member.Name, "GetIUnknownImpl"))
                {
                    InitializeIUnknown(caller, handle, stack, ref top);
                    return null;
                }
                if (initializer is not null && insn.OpCode == ILOpCode.Call && top >= 3
                    && stack[top - 3].StaticByte is not null
                    && compilation.ResolveMethodHandle(module, handle, caller.Context) is
                        { IsStatic: true, Name: "InitBlock" or "InitBlockUnaligned",
                            DeclaringClass.FullName: "System.Runtime.CompilerServices.Unsafe",
                            Module.AssemblyName: "System.Private.CoreLib", Signature.ReturnType.Primitive: PrimitiveTypeCode.Void,
                            Signature.ParameterTypes: [{ Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.Byte },
                                { Primitive: PrimitiveTypeCode.Byte }, { Primitive: PrimitiveTypeCode.UInt32 }] })
                {
                    FillStaticByte(stack, ref top);
                    return null;
                }
                if (initializer is not null && member.Parent.Kind == HandleKind.TypeReference
                    && IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)member.Parent, "Type"))
                    return TypePredicate(caller, insn, stack, ref top);
                if (initializer is not null && insn.OpCode == ILOpCode.Call
                    && SpanCall(caller, insn, stack, ref top) is { } span)
                    return span;
                if (initializer is not null && insn.OpCode == ILOpCode.Call && top > 0
                    && member.Parent.Kind == HandleKind.TypeReference && module.Reader.StringComparer.Equals(member.Name, "AsSpan"))
                    return StringSpan(caller, insn, stack[--top]);
                if (member.Parent.Kind == HandleKind.TypeReference
                    && IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)member.Parent, "String"))
                {
                    var signature = module.Reader.GetBlobReader(member.Signature);
                    bool indexed = module.Reader.StringComparer.Equals(member.Name, "get_Chars");
                    if ((!indexed && !module.Reader.StringComparer.Equals(member.Name, "get_Length"))
                        || signature.Length != (indexed ? 4 : 3) || signature.ReadByte() != 0x20
                        || signature.ReadByte() != (indexed ? 1 : 0)
                        || signature.ReadSignatureTypeCode() != (indexed ? SignatureTypeCode.Char : SignatureTypeCode.Int32)
                        || indexed && signature.ReadSignatureTypeCode() != SignatureTypeCode.Int32)
                        throw UnsupportedCall(module, handle, insn);
                    if (top < (indexed ? 2 : 1) || indexed && stack[top - 1].Kind != StackKind.I4)
                        throw new NotSupportedException("invalid string accessor arguments");
                    int index = indexed ? (int)stack[--top].Bits : 0;
                    if (stack[--top].Text is not { } text)
                        throw new NotSupportedException("cannot read a null string");
                    if (indexed && (uint)index >= (uint)text.Length)
                        throw new NotSupportedException("constant string index is out of range");
                    return ConstValue.I4(indexed ? text[index] : text.Length);
                }
                if (member.Parent.Kind is not (HandleKind.TypeReference or HandleKind.TypeDefinition))
                    throw UnsupportedCall(module, handle, insn);
            }
            MethodInfo? target;
            if (initializer is not null)
            {
                // callvirt is also the C# null check on a nonvirtual method.
                // Execute checks the exact non-null instance and the IL body.
                target = InitializerCall(caller, handle);
                if (target is { IsStatic: false, IsVirtual: false, DeclaringClass.IsValueType: false,
                    Name: not (".ctor" or ".cctor"), ConstantMode: ConstantMode.None }
                    && (target.Signature.ReturnType.IsVoid || IsInstanceScalar(target.Signature.ReturnType))
                    && target.Signature.ParameterTypes.All(IsInstanceScalar))
                    return InvokeHelper(target, stack, ref top, depth);
                if (insn.OpCode != ILOpCode.Call || target is null
                    || target.Name is ".ctor" or ".cctor"
                    || (target.IsStatic
                        ? target.DeclaringClass != initializer.DeclaringClass
                            && (target.DeclaringClass.IsInterface || target.DeclaringClass.DeclaredStaticCctor is not null
                                && !IsAddressHelper(target))
                        : !target.DeclaringClass.IsValueType)
                    || target.ConstantMode != ConstantMode.None)
                    throw UnsupportedCall(module, handle, insn);
                if (compilation.BodyEntryInitializer(target) is { } trigger && trigger != initializer
                    && IsAddressHelper(target))
                    ReadOnlyFields(target.DeclaringClass, depth);
            }
            else if (insn.OpCode != ILOpCode.Call || handle.Kind is not (HandleKind.MethodDefinition or HandleKind.MemberReference)
                || compilation.DeclaringDefinitionOf(module, handle)?.Module.ConstantModes is null
                || (target = compilation.ResolveMethodHandle(module, handle, caller.Context)) is null
                || target.ConstantMode == ConstantMode.None)
                throw UnsupportedCall(module, handle, insn);
            return InvokeHelper(target, stack, ref top, depth);
        }

        private ConstValue? InvokeHelper(MethodInfo target, ConstValue[] stack, ref int top, int depth,
            bool resolvedCall = false)
        {
            int count = target.Signature.ParameterTypes.Length + (target.IsStatic ? 0 : 1);
            if (count > top)
                throw new NotSupportedException("missing constant helper arguments");
            var args = new ConstValue[count];
            top -= count;
            Array.Copy(stack, top, args, 0, count);
            NoteHelper(target);
            var result = Execute(target, args, depth + 1, resolvedCall: resolvedCall);
            return target.Signature.ReturnType.IsVoid ? null : result;
        }

        private void NoteHelper(MethodInfo target)
        {
            if ((_seenHelpers ??= new()).Add(target))
                (Helpers ??= new()).Add(target);
        }

        private NotSupportedException UnsupportedCall(Module module, EntityHandle handle, Instruction insn)
        {
            string? owner = compilation.CallTargetTypeName(module, handle);
            string name = compilation.CallTargetMethodName(module, handle) ?? $"token 0x{insn.Token:X8}";
            string target = owner is null ? name : owner + "." + name;
            string rule = insn.OpCode == ILOpCode.Callvirt
                ? "constant evaluation supports callvirt only for string.Length and string[index]"
                : "constant evaluation supports string.Length, string[index] and direct calls to static "
                    + "non-generic [ConstExpr] or [ConstEval] helpers";
            return new NotSupportedException($"{target} at IL_{insn.Offset:X4}: {rule}");
        }

        private static ConstValue Binary(ILOpCode op, ConstValue left, ConstValue right)
        {
            if (left.Kind == StackKind.Ref && right.Kind == StackKind.Ref
                && op is ILOpCode.Ceq or ILOpCode.Beq or ILOpCode.Bne_un or ILOpCode.Cgt_un)
                return CompareReference(op, left, right);
            if (left.Kind == StackKind.R8 && right.Kind == StackKind.R8)
            {
                // Floating .un predicates include unordered operands. Negate the
                // opposite ordered predicate so a NaN on either side compares true.
                double x = left.Number, y = right.Number;
                bool match = op switch
                {
                    ILOpCode.Beq or ILOpCode.Ceq => x == y,
                    ILOpCode.Bne_un => x != y,
                    ILOpCode.Blt or ILOpCode.Clt => x < y,
                    ILOpCode.Bgt or ILOpCode.Cgt => x > y,
                    ILOpCode.Ble => x <= y,
                    ILOpCode.Bge => x >= y,
                    ILOpCode.Blt_un or ILOpCode.Clt_un => !(x >= y),
                    ILOpCode.Bgt_un or ILOpCode.Cgt_un => !(x <= y),
                    ILOpCode.Ble_un => !(x > y),
                    ILOpCode.Bge_un => !(x < y),
                    _ => throw new NotSupportedException("unsupported floating-point operation"),
                };
                return ConstValue.I4(match ? 1 : 0);
            }
            bool shift = op is ILOpCode.Shl or ILOpCode.Shr or ILOpCode.Shr_un;
            if (left.Kind is not (StackKind.I4 or StackKind.I8) || right.Kind != (shift ? StackKind.I4 : left.Kind))
                throw new NotSupportedException($"expected integer operands for {op}");
            long a = left.Bits, b = right.Bits;
            bool narrow = left.Kind == StackKind.I4;
            if (op is ILOpCode.Div or ILOpCode.Rem or ILOpCode.Div_un or ILOpCode.Rem_un && b == 0)
                throw new NotSupportedException("division by zero in constant method");
            if (op is ILOpCode.Div or ILOpCode.Rem && b == -1 && a == (narrow ? int.MinValue : long.MinValue))
                throw new NotSupportedException("signed division overflow in constant method");
            int count = (int)b & (narrow ? 31 : 63);
            long result = unchecked(op switch
            {
                ILOpCode.Add => a + b,
                ILOpCode.Sub => a - b,
                ILOpCode.Mul => a * b,
                ILOpCode.Div => a / b,
                ILOpCode.Rem => a % b,
                ILOpCode.Div_un => (long)(left.Unsigned / right.Unsigned),
                ILOpCode.Rem_un => (long)(left.Unsigned % right.Unsigned),
                ILOpCode.And => a & b,
                ILOpCode.Or => a | b,
                ILOpCode.Xor => a ^ b,
                ILOpCode.Shl => a << count,
                ILOpCode.Shr => a >> count,
                ILOpCode.Shr_un => (long)(left.Unsigned >> count),
                ILOpCode.Beq or ILOpCode.Ceq => a == b ? 1 : 0,
                ILOpCode.Bne_un => a != b ? 1 : 0,
                ILOpCode.Blt or ILOpCode.Clt => a < b ? 1 : 0,
                ILOpCode.Bgt or ILOpCode.Cgt => a > b ? 1 : 0,
                ILOpCode.Ble => a <= b ? 1 : 0,
                ILOpCode.Bge => a >= b ? 1 : 0,
                ILOpCode.Blt_un or ILOpCode.Clt_un => left.Unsigned < right.Unsigned ? 1 : 0,
                ILOpCode.Bgt_un or ILOpCode.Cgt_un => left.Unsigned > right.Unsigned ? 1 : 0,
                ILOpCode.Ble_un => left.Unsigned <= right.Unsigned ? 1 : 0,
                ILOpCode.Bge_un => left.Unsigned >= right.Unsigned ? 1 : 0,
                _ => throw new NotSupportedException($"unsupported instruction {op} during constant evaluation"),
            });
            return narrow || op is ILOpCode.Ceq or ILOpCode.Clt or ILOpCode.Clt_un or ILOpCode.Cgt or ILOpCode.Cgt_un
                ? ConstValue.I4(result) : ConstValue.I8(result);
        }

        // String identity is not a constant property, so only null tests compare references.
        // cgt.un against null is the IL form of a not-null test.
        private static ConstValue CompareReference(ILOpCode op, ConstValue left, ConstValue right)
        {
            bool leftNull = !left.IsTrue, rightNull = !right.IsTrue;
            if (!leftNull && !rightNull)
                throw new NotSupportedException($"{op} compares string references only with null");
            bool result = op == ILOpCode.Cgt_un ? !leftNull && rightNull
                : (leftNull == rightNull) == (op != ILOpCode.Bne_un);
            return ConstValue.I4(result ? 1 : 0);
        }
    }
}
