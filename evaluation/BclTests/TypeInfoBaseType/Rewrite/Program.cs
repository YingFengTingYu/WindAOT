using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Reflection;

// Create a valid CLR MemberRef whose declaring type is TypeInfo. A modern
// C# compiler can otherwise emit the inherited property as Type::get_BaseType,
// which would not actually test the older xUnit call site.
if (args.Length != 2)
    return 2;
using var assembly = AssemblyDefinition.ReadAssembly(args[0]);
ModuleDefinition module = assembly.MainModule;
TypeDefinition program = module.Types.Single(t => t.Name == "Program");
MethodDefinition legacy = program.Methods.Single(m => m.Name == "Legacy");
Instruction call = legacy.Body.Instructions.Single(i =>
    i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference m && m.Name == "get_BaseType");
var original = (MethodReference)call.Operand;
var target = new MethodReference("get_BaseType", module.ImportReference(original.ReturnType),
    module.ImportReference(typeof(TypeInfo)))
{
    HasThis = true,
    CallingConvention = original.CallingConvention
};
call.Operand = module.ImportReference(target);
assembly.Write(args[1]);
using var check = AssemblyDefinition.ReadAssembly(args[1]);
var checkedCall = check.MainModule.Types.Single(t => t.Name == "Program").Methods.Single(m => m.Name == "Legacy")
    .Body.Instructions.Single(i => i.Operand is MethodReference m && m.Name == "get_BaseType");
var checkedRef = (MethodReference)checkedCall.Operand;
if (checkedRef.DeclaringType.FullName != "System.Reflection.TypeInfo")
    throw new InvalidOperationException("fixture does not contain the legacy MemberRef");
Console.WriteLine("Verified legacy MemberRef: " + checkedRef.FullName);
return 0;
