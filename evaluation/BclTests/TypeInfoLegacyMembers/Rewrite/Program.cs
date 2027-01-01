using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Reflection;
if (args.Length != 2) return 2;
using var assembly = AssemblyDefinition.ReadAssembly(args[0]);
ModuleDefinition module = assembly.MainModule;
var names = new HashSet<string> { "get_IsGenericType", "get_IsGenericTypeDefinition", "get_IsArray", "get_IsEnum", "get_IsValueType", "get_IsAbstract", "get_IsSealed", "get_Assembly", "get_FullName", "get_BaseType", "get_GenericTypeArguments", "GetArrayRank", "GetElementType", "GetGenericTypeDefinition" };
var replaced = new HashSet<string>();
foreach(var m in module.Types.Single(t => t.Name == "Program").Methods.Where(m => m.Name.StartsWith("Legacy")))
foreach(var i in m.Body.Instructions)
{
    if(i.OpCode != OpCodes.Callvirt || i.Operand is not MethodReference original || !names.Contains(original.Name)) continue;
    if(original.DeclaringType.FullName is not ("System.Type" or "System.Reflection.MemberInfo" or "System.Reflection.TypeInfo")) continue;
    var target = new MethodReference(original.Name, module.ImportReference(original.ReturnType), module.ImportReference(typeof(TypeInfo))) { HasThis = true, CallingConvention = original.CallingConvention };
    foreach(var parameter in original.Parameters) target.Parameters.Add(new ParameterDefinition(module.ImportReference(parameter.ParameterType)));
    i.Operand = module.ImportReference(target);
    replaced.Add(original.Name);
}
if(!replaced.SetEquals(names)) throw new InvalidOperationException("Missing legacy names: " + string.Join(",", names.Except(replaced)));
assembly.Write(args[1]);
using var check = AssemblyDefinition.ReadAssembly(args[1]);
var actual = check.MainModule.GetMemberReferences().OfType<MethodReference>().Where(m => m.DeclaringType.FullName == "System.Reflection.TypeInfo").Select(m => m.Name).ToHashSet();
if(!names.IsSubsetOf(actual)) throw new InvalidOperationException("Missing rewritten members");
foreach(var name in names.Order()) Console.WriteLine("Verified TypeInfo legacy MemberRef: " + name);
return 0;
