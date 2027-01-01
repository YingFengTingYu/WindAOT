using Mono.Cecil;
using var asm = AssemblyDefinition.ReadAssembly(args[0]);
var method=asm.MainModule.Types.First(t=>t.Name=="FlagsFixture").Methods.First(m=>m.Name=="Flags");
method.Parameters.First(p=>p.Name=="lcid").Attributes |= ParameterAttributes.Lcid;
method.Parameters.First(p=>p.Name=="retval").Attributes |= ParameterAttributes.Retval;
method.MethodReturnType.Attributes |= ParameterAttributes.Retval;
asm.Write(args[1]);
