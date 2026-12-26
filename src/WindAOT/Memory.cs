using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool Memory(Instruction i)
    {
        Code op = i.OpCode.Code;
        TypeReference Operand() => Bind((TypeReference)i.Operand);
        switch (op)
        {
            case Code.Localloc:
                Push(Core.UIntPtr, $"local_memory.reserve({Pop().Name})"); Check(); break;
            case Code.Initblk:
            case Code.Cpblk:
                var bytes = Pop();
                var source = Pop();
                var dest = Pop();
                if (op == Code.Initblk)
                    Line($"if ({bytes.Name}) std::memset({Pointer(dest)}, int({source.Name} & 255u), {bytes.Name});");
                else
                    Line($"if ({bytes.Name}) std::memmove({Pointer(dest)}, {Pointer(source)}, {bytes.Name});");
                break;
            case Code.Ldftn:
            case Code.Ldvirtftn:
                LoadFunction((MethodReference)i.Operand, op == Code.Ldvirtftn);
                break;
            case Code.Calli:
                IndirectCall((CallSite)i.Operand);
                break;
            case Code.Sizeof: Push(Core.UInt32, $"{c.SizeOf(Operand())}u"); break;
            case Code.Ldtoken when i.Operand is FieldReference field:
                stack.Add(new Value(Core.IntPtr, c.Rva(field), "rva", field)); break;
            case Code.Ldtoken when i.Operand is TypeReference:
                var layout = c.Describe(Operand());
                stack.Add(new Value(Operand(), layout.Name, "type")); break;
            case Code.Ldsfld:
            case Code.Ldsflda:
            case Code.Stsfld:
            case Code.Ldfld:
            case Code.Ldflda:
            case Code.Stfld:
                Field((FieldReference)i.Operand, op); break;
            case Code.Newarr:
                var count = Pop();
                var array = new ArrayType(Operand());
                Push(array, $"new_array({c.Describe(array).Name}, {count.Name}, {c.SizeOf(array.ElementType)}u)");
                Check(); break;
            case Code.Ldlen:
                var arr = Pop(); NotNull(arr);
                Push(Core.UIntPtr, $"{arr.Name}->length"); break;
            case Code.Ldelema:
            case Code.Ldelem_Any:
            case Code.Stelem_Any:
            case Code.Ldelem_I:
            case Code.Ldelem_I1:
            case Code.Ldelem_I2:
            case Code.Ldelem_I4:
            case Code.Ldelem_I8:
            case Code.Ldelem_U1:
            case Code.Ldelem_U2:
            case Code.Ldelem_U4:
            case Code.Ldelem_R4:
            case Code.Ldelem_R8:
            case Code.Ldelem_Ref:
            case Code.Stelem_I:
            case Code.Stelem_I1:
            case Code.Stelem_I2:
            case Code.Stelem_I4:
            case Code.Stelem_I8:
            case Code.Stelem_R4:
            case Code.Stelem_R8:
            case Code.Stelem_Ref:
                ArrayAccess(i); break;
            case Code.Ldind_I:
            case Code.Ldind_I1:
            case Code.Ldind_I2:
            case Code.Ldind_I4:
            case Code.Ldind_I8:
            case Code.Ldind_U1:
            case Code.Ldind_U2:
            case Code.Ldind_U4:
            case Code.Ldind_R4:
            case Code.Ldind_R8:
            case Code.Ldind_Ref:
            case Code.Ldobj:
            case Code.Stind_I:
            case Code.Stind_I1:
            case Code.Stind_I2:
            case Code.Stind_I4:
            case Code.Stind_I8:
            case Code.Stind_R4:
            case Code.Stind_R8:
            case Code.Stind_Ref:
            case Code.Stobj:
            case Code.Cpobj:
            case Code.Initobj:
                Indirect(i); break;
            case Code.Box:
            case Code.Unbox:
            case Code.Unbox_Any:
            case Code.Isinst:
            case Code.Castclass:
                Cast(Operand(), op); break;
            default: return false;
        }
        return true;
    }

    private void Rectangular(string name, ArrayType array, Value? self, Value[] args)
    {
        int rank = array.Rank;
        if (args.Length != rank + (name == "Set" ? 1 : 0) || rank < 2)
            throw new Diagnostic($"Unsupported nonzero lower bounds or invalid array operation '{array}::{name}'.");
        string indices = "{" + string.Join(", ", args.Take(rank).Select(x => x.Name)) + "}";
        var element = array.ElementType;
        int stride = c.SizeOf(element);
        if (name == ".ctor")
        {
            Push(array, $"new_rectangular({c.Describe(array).Name}, {stride}u, {indices})");
            Check();
            return;
        }
        var obj = self ?? throw new Diagnostic("Missing array receiver.");
        NotNull(obj);
        var index = Temp(Core.UInt32, $"rectangular_index({obj.Name}, {indices})");
        Check();
        string ptr = $"data({obj.Name}) + size_t({index.Name}) * {stride}u";
        if (name == "Set")
        {
            if (c.Category(element) == Kind.Reference)
                Guard($"{args[^1].Name} && !array_accepts({obj.Name}->type, {args[^1].Name}->type)", "ArrayTypeMismatchException");
            Write(element, ptr, args[^1]);
        }
        else if (name is "Get" or "Address")
        {
            if (name == "Address" && c.Category(element) == Kind.Reference && current.Previous?.OpCode.Code != Code.Readonly)
                Guard($"{obj.Name}->type != {c.Describe(array).Name}", "ArrayTypeMismatchException");
            Read(element, ptr, name == "Address");
        }
        else throw new Diagnostic($"Unsupported array operation '{name}'.");
    }

    private void Init(TypeReference type)
    {
        if (Method.Name == ".cctor" && plan.Context.Owner.Key() == type.Key()) return;
        if (c.Initializer(type) is { } init) { Line(init + "();"); Check(); }
    }

    private string Pointer(Value v) => c.Category(v.Type) switch
    {
        Kind.Address => v.Name,
        Kind.Native => $"reinterpret_cast<byte*>({v.Name})",
        _ => throw new Diagnostic($"Expected pointer, got {v.Type}.")
    };

    private void KnownAddress(TypeReference type, string p, bool track) =>
        stack.Add(Temp(new ByReferenceType(type), p, track) with { NonNull = true });

    private void Read(TypeReference type, string p, bool checkedAddress = false)
    {
        // ldflda, ldelema, rectangular Address and unbox have already checked
        // their receivers. Keep the interior root even when the address is known.
        if (checkedAddress) KnownAddress(type, p, track: true);
        else Push(type, c.ReadValue(type, $"load<{c.Storage(type)}>({p})"));
    }

    private void Write(TypeReference type, string p, Value v) =>
        Line($"store<{c.Storage(type)}>({p}, {As(v, type)});");

    private void Field(FieldReference f, Code op)
    {
        var owner = Bind(f.DeclaringType);
        var type = new Binding(owner).Bind(f.FieldType);
        bool store = op is Code.Stfld or Code.Stsfld;
        bool address = op is Code.Ldflda or Code.Ldsflda;
        if (op is Code.Ldsfld or Code.Stsfld or Code.Ldsflda)
        {
            if (address && f.Resolve().RVA != 0)
            {
                // Taking an RVA field's address still triggers initialization
                // of its declaring type before the first static field use.
                Init(owner);
                KnownAddress(type, c.Rva(f), track: false);
                return;
            }
            if (owner.Framework() && !c.FrameworkIL(owner))
            {
                if (op != Code.Ldsfld) throw new Diagnostic($"Unsupported framework field access '{f}'.");
                switch (owner.FullName + "::" + f.Name)
                {
                    case "System.BitConverter::IsLittleEndian": stack.Add(Temp(Core.Boolean, "target_little_endian") with { KnownTruth = !c.Target.BigEndian }); break;
                    case "Microsoft.Win32.Registry::ClassesRoot" when c.Windows:
                    case "Microsoft.Win32.Registry::CurrentUser" when c.Windows:
                    case "Microsoft.Win32.Registry::LocalMachine" when c.Windows:
                        Push(type, c.Shared(type, f.Name switch { "ClassesRoot" => "1u", "CurrentUser" => "2u", _ => "3u" }));
                        Check();
                        break;
                    case "System.Uri::UriSchemeHttp" when c.Windows: Push(type, c.Literal("http")); Check(); break;
                    case "System.Uri::UriSchemeHttps" when c.Windows: Push(type, c.Literal("https")); Check(); break;
                    case "System.Diagnostics.Stopwatch::Frequency" when c.Windows: Push(type, "performance_frequency()"); break;
                    case "System.Diagnostics.Stopwatch::IsHighResolution" when c.Windows: Push(type, "1u"); break;
                    case "System.Globalization.TextInfo::Invariant" when c.Windows: Push(type, c.Shared(type, "LOCALE_INVARIANT")); Check(); break;
                    case "System.Guid::Empty": Push(type, "{}"); break;
                    case "System.IntPtr::Zero": case "System.UIntPtr::Zero": Push(type, "0"); break;
                    case "System.String::Empty": Push(Core.String, c.Literal("")); Check(); break;
                    case "System.Double::NaN":
                    case "System.Single::NaN":
                        Push(type, $"std::numeric_limits<{c.Cpp(type)}>::quiet_NaN()"); break;
                    default: throw new Diagnostic($"Unsupported framework field '{f}'.");
                }
                return;
            }
            Init(owner);
            if (f.Resolve().RVA != 0) throw new Diagnostic($"Direct access to RVA field '{f}' requires a typed view.");
            string name = c.Global(owner, f, type);
            if (store) Line($"{name} = {As(Pop(), type)};");
            else if (address) KnownAddress(type, $"addr({name})", track: false);
            else Push(type, c.ReadValue(type, name));
            return;
        }
        Value value = store ? Pop() : default;
        var receiver = Pop();
        var layout = c.Describe(owner);
        if (!layout.Fields.TryGetValue(f.Name, out var field))
            throw new Diagnostic($"Missing field layout for {f}.");
        string pointer;
        switch (c.Category(receiver.Type))
        {
            case Kind.Reference: NotNull(receiver); pointer = $"data({receiver.Name})"; break;
            case Kind.Value: pointer = $"addr({receiver.Name})"; break;
            default: NotNull(receiver); pointer = Pointer(receiver); break;
        }
        pointer += " + " + field.Offset;
        if (store) Write(field.Type, pointer, value);
        else Read(field.Type, pointer, address);
    }

    private TypeReference AccessType(Instruction i, TypeReference? element) => i.OpCode.Code switch
    {
        Code.Ldelem_I1 or Code.Ldind_I1 or Code.Stelem_I1 or Code.Stind_I1 => Core.SByte,
        Code.Ldelem_U1 or Code.Ldind_U1 => Core.Byte,
        Code.Ldelem_I2 or Code.Ldind_I2 or Code.Stelem_I2 or Code.Stind_I2 => Core.Int16,
        Code.Ldelem_U2 or Code.Ldind_U2 => Core.UInt16,
        Code.Ldelem_I4 or Code.Ldind_I4 or Code.Stelem_I4 or Code.Stind_I4 => Core.Int32,
        Code.Ldelem_U4 or Code.Ldind_U4 => Core.UInt32,
        Code.Ldelem_I8 or Code.Ldind_I8 or Code.Stelem_I8 or Code.Stind_I8 => Core.Int64,
        Code.Ldelem_I or Code.Ldind_I or Code.Stelem_I or Code.Stind_I => Core.IntPtr,
        Code.Ldelem_R4 or Code.Ldind_R4 or Code.Stelem_R4 or Code.Stind_R4 => Core.Single,
        Code.Ldelem_R8 or Code.Ldind_R8 or Code.Stelem_R8 or Code.Stind_R8 => Core.Double,
        Code.Ldelem_Ref or Code.Ldind_Ref or Code.Stelem_Ref or Code.Stind_Ref => element ?? Core.Object,
        _ => Bind((TypeReference)i.Operand)
    };

    private void ArrayAccess(Instruction i)
    {
        bool store = i.OpCode.Name.StartsWith("stelem", StringComparison.Ordinal);
        Value v = store ? Pop() : default;
        var index = Pop();
        var arr = Pop();
        var element = (arr.Type as ArrayType)?.ElementType;
        var type = AccessType(i, element);
        if (element != null && c.SizeOf(element) != c.SizeOf(type))
            throw new Diagnostic($"Array element width mismatch ({element} and {type}).");
        NotNull(arr);
        Guard($"{index.Name} >= {arr.Name}->length", "IndexOutOfRangeException");
        if (i.OpCode.Code == Code.Ldelema && i.Previous?.OpCode.Code != Code.Readonly &&
            c.Category(type) == Kind.Reference)
            Guard($"{arr.Name}->type != {c.Describe(new ArrayType(type)).Name}", "ArrayTypeMismatchException");
        string address = $"data({arr.Name}) + size_t({index.Name}) * {c.SizeOf(type)}u";
        if (store)
        {
            if (c.Category(type) == Kind.Reference)
                Guard($"{v.Name} && !array_accepts({arr.Name}->type, {v.Name}->type)", "ArrayTypeMismatchException");
            Write(type, address, v);
        }
        else Read(type, address, i.OpCode.Code == Code.Ldelema);
    }

    private void Indirect(Instruction i)
    {
        bool store = i.OpCode.Name.StartsWith("st", StringComparison.Ordinal);
        var v = store || i.OpCode.Code == Code.Cpobj ? Pop() : default;
        var address = Pop();
        var type = AccessType(i, (address.Type as TypeSpecification)?.ElementType);
        NotNull(address);
        string p = Pointer(address);
        if (i.OpCode.Code == Code.Initobj) Line($"std::memset({p}, 0, {c.SizeOf(type)}u);");
        else if (i.OpCode.Code == Code.Cpobj)
        {
            NotNull(v);
            Line($"std::memmove({p}, {Pointer(v)}, {c.SizeOf(type)}u);");
        }
        else if (store) Write(type, p, v);
        else Read(type, p);
    }

    private void Cast(TypeReference type, Code op)
    {
        var l = c.Describe(type);
        var v = Pop();
        if (type is GenericInstanceType generic && generic.ElementType.FullName == "System.Nullable`1")
        {
            var underlying = generic.GenericArguments[0];
            var payload = c.Describe(underlying);
            int offset = l.Fields["value"].Offset;
            if (op == Code.Box)
            {
                c.Constructed(underlying);
                var box = Temp(Core.Object, "nullptr");
                Line($"if (load<uint8_t>(addr({v.Name}))) {{");
                Line($"    {box.Name} = allocate({payload.Name}, {payload.Size}u);");
                Check();
                Line($"    std::memcpy(data({box.Name}), addr({v.Name}) + {offset}, {payload.Size}u);");
                Line("}");
                stack.Add(box);
            }
            else if (op == Code.Unbox_Any)
            {
                var output = Temp(type, "{}");
                Line($"if ({v.Name}) {{");
                Guard($"{v.Name}->type != {payload.Name}", "InvalidCastException");
                Line($"    store<uint8_t>(addr({output.Name}), 1u);");
                Line($"    std::memcpy(addr({output.Name}) + {offset}, data({v.Name}), {payload.Size}u);");
                Line("}");
                stack.Add(output);
            }
            else if (op == Code.Isinst)
            {
                Push(Core.Object, $"{v.Name} && {v.Name}->type == {payload.Name} ? {v.Name} : nullptr");
            }
            else throw new Diagnostic($"Unsupported nullable conversion: {op}.");
            return;
        }
        if (op == Code.Box)
        {
            if (c.Category(type) == Kind.Reference) { stack.Add(v); return; }
            c.Constructed(type);
            var box = Temp(Core.Object, $"allocate({l.Name}, {l.Size})");
            Check();
            Write(type, $"data({box.Name})", v);
            stack.Add(box);
            return;
        }
        if (op == Code.Isinst)
        {
            Push(c.Category(type) == Kind.Reference ? type : Core.Object,
                $"{v.Name} && instance({v.Name}->type, {l.Name}) ? {v.Name} : nullptr");
            return;
        }
        if (op == Code.Castclass || c.Category(type) == Kind.Reference)
        {
            Guard($"{v.Name} && !instance({v.Name}->type, {l.Name})", "InvalidCastException");
            stack.Add(new Value(type, v.Name));
            return;
        }
        NotNull(v);
        Guard($"{v.Name}->type != {l.Name}", "InvalidCastException");
        Read(type, $"data({v.Name})", op == Code.Unbox);
    }
}
