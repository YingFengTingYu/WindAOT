// Build this helper once. None of the generated assemblies runs on the host.
using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

const string Poll = "windaot_android_poll_event";
const string Command = "windaot_android_command";
const string Present = "windaot_android_present_rgba";
var invalid = new Dictionary<string, string>();
var writer = new WriterParameters { DeterministicMvid = true, Timestamp = 0 };

Emit("single", false, [Command]);
Emit("library", true, [Poll, Command, Present]);
Emit("ordinary", false, [Command], m => m.PInvokeInfo.Module.Name = "other");
Emit("near-name", false, [Command], m => m.PInvokeInfo.EntryPoint += "_other");

Reject("spelling", Command, m => m.PInvokeInfo.IsNoMangle = false);
Reject("convention", Poll, m => m.PInvokeInfo.IsCallConvStdCall = true);
Reject("last-error", Command, m => m.PInvokeInfo.SupportsLastError = true);
Reject("no-preserve", Present, m => m.IsPreserveSig = false);
Reject("marshal-arg", Command, m => m.Parameters[0].MarshalInfo = new MarshalInfo(NativeType.I4));
Reject("marshal-result", Poll, m => m.MethodReturnType.MarshalInfo = new MarshalInfo(NativeType.I4));
Reject("instance", Command, m => { m.IsStatic = false; m.HasThis = true; });
Reject("generic-method", Poll, m => m.GenericParameters.Add(new GenericParameter("T", m)));
Reject("generic-owner", Present, m => m.DeclaringType.GenericParameters.Add(new GenericParameter("T", m.DeclaringType)));
Reject("unsigned-return", Present, m => m.ReturnType = m.Module.TypeSystem.UInt32);
Reject("missing-timeout", Poll, m => m.Parameters.RemoveAt(4));
Reject("extra-arg", Command, m => m.Parameters.Add(new ParameterDefinition(m.Module.TypeSystem.Int32)));
Reject("ref-words", Poll, m => m.Parameters[0].ParameterType = new ByReferenceType(m.Module.TypeSystem.Int32));
Reject("poll-utf16", Poll, m => m.Parameters[2].ParameterType = new PointerType(m.Module.TypeSystem.UInt16));
Reject("command-void", Command, m => m.Parameters[3].ParameterType = new PointerType(m.Module.TypeSystem.Void));
Reject("command-intptr", Command, m => m.Parameters[3].ParameterType = m.Module.TypeSystem.IntPtr);
Reject("unsigned-length", Command, m => m.Parameters[4].ParameterType = m.Module.TypeSystem.UInt32);
Reject("signed-rgba", Present, m => m.Parameters[2].ParameterType = new PointerType(m.Module.TypeSystem.SByte), true);
Reject("wide-stride", Present, m => m.Parameters[6].ParameterType = m.Module.TypeSystem.Int64);
File.WriteAllText(Path.Combine(args[0], "invalid.json"), System.Text.Json.JsonSerializer.Serialize(invalid));

void Reject(string name, string symbol, Action<MethodDefinition> change, bool library = false)
{
    Emit(name, library, [symbol], change);
    invalid.Add(name, symbol);
}

void Emit(string name, bool library, string[] symbols, Action<MethodDefinition>? change = null)
{
    var dir = Directory.CreateDirectory(Path.Combine(args[0], name)).FullName;
    using var app = Module("Probe.dll", ModuleKind.Console);
    using var dependency = library ? Module("Bridge.dll", ModuleKind.Dll) : null;
    var module = dependency ?? app;
    var types = module.TypeSystem;
    var imports = new TypeDefinition("", "Imports", TypeAttributes.Public, types.Object);
    module.Types.Add(imports);
    var native = new ModuleReference("__Internal");
    module.ModuleReferences.Add(native);
    var body = Body(module, "Run");
    var il = body.Body.GetILProcessor();
    foreach (var symbol in symbols)
    {
        var method = new MethodDefinition("Alias" + imports.Methods.Count,
            MethodAttributes.Static | MethodAttributes.Public | MethodAttributes.PInvokeImpl, types.Int32)
        {
            IsPreserveSig = true,
            PInvokeInfo = new PInvokeInfo(PInvokeAttributes.NoMangle | PInvokeAttributes.CallConvCdecl, symbol, native)
        };
        imports.Methods.Add(method);
        var i = types.Int32;
        var text = new PointerType(types.Char);
        TypeReference[] signature = symbol switch
        {
            Poll => [new PointerType(i), i, text, i, i],
            Command => [i, i, i, text, i],
            Present => [i, i, new PointerType(types.Byte), i, i, i, i],
            _ => throw new ArgumentOutOfRangeException()
        };
        foreach (var type in signature)
            method.Parameters.Add(new ParameterDefinition(type));
        change?.Invoke(method);

        // Keep each call's IL stack consistent even when the native signature is invalid.
        if (method.HasThis)
            il.Emit(OpCodes.Ldnull);
        foreach (var parameter in method.Parameters)
        {
            var type = parameter.ParameterType;
            if (type is ByReferenceType reference)
            {
                var local = new VariableDefinition(reference.ElementType);
                body.Body.Variables.Add(local);
                il.Emit(OpCodes.Ldloca, local);
            }
            else
            {
                il.Emit(OpCodes.Ldc_I4_0);
                if (type.IsPointer || type.MetadataType == MetadataType.IntPtr)
                    il.Emit(OpCodes.Conv_U);
                if (type.MetadataType == MetadataType.Int64)
                    il.Emit(OpCodes.Conv_I8);
            }
        }
        MethodReference call = method;
        if (method.HasGenericParameters)
            call = new GenericInstanceMethod(method) { GenericArguments = { i } };
        if (imports.HasGenericParameters)
        {
            var owner = new GenericInstanceType(imports) { GenericArguments = { i } };
            call = new MethodReference(method.Name, method.ReturnType, owner);
            foreach (var parameter in method.Parameters)
                call.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
        }
        il.Emit(OpCodes.Call, call);
        il.Emit(OpCodes.Pop);
    }
    il.Emit(OpCodes.Ret);
    if (dependency != null)
    {
        dependency.Write(Path.Combine(dir, dependency.Name), writer);
        app.EntryPoint = Body(app, "Main");
        var entry = app.EntryPoint.Body.GetILProcessor();
        entry.Emit(OpCodes.Call, app.ImportReference(body));
        entry.Emit(OpCodes.Ret);
    }
    else
        app.EntryPoint = body;
    app.Write(Path.Combine(dir, app.Name), writer);
}

static ModuleDefinition Module(string name, ModuleKind kind)
{
    var module = ModuleDefinition.CreateModule(name, kind);
    module.AssemblyReferences.Add(AssemblyNameReference.Parse(
        "System.Runtime, Version=11.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"));
    return module;
}

static MethodDefinition Body(ModuleDefinition module, string name)
{
    var type = new TypeDefinition("", "Program", TypeAttributes.Public, module.TypeSystem.Object);
    module.Types.Add(type);
    var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
    type.Methods.Add(method);
    return method;
}
