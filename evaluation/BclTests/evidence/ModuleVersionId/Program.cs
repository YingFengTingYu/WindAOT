using System.Reflection;
using System.Linq;
using System.Runtime.CompilerServices;
static void Print(string label, Module m) {
 var id=m.ModuleVersionId;
 Console.WriteLine(label+":"+id.ToString("D")+":"+Convert.ToHexString(id.ToByteArray()));
}
var module=typeof(ProbeMarker).Module;
Print("type-module",module);
Print("assembly-module",typeof(ProbeMarker).Assembly.ManifestModule);
Print("entry-module",Assembly.GetEntryAssembly()!.ManifestModule);
Console.WriteLine("module-extensions:"+module.HasModuleVersionId()+":"+(module.GetModuleVersionId()==module.ModuleVersionId));
Console.WriteLine("module-reflect:"+(((Guid)typeof(Module).GetProperty("ModuleVersionId")!.GetValue(module)!)==module.ModuleVersionId));
Console.WriteLine("core-nonempty:"+(typeof(object).Module.ModuleVersionId!=Guid.Empty));
Console.WriteLine("linq-nonempty:"+(typeof(Enumerable).Module.ModuleVersionId!=Guid.Empty));
Console.WriteLine("distinct:"+(typeof(object).Module.ModuleVersionId!=module.ModuleVersionId));
try { Module m=null!; Console.WriteLine(m.ModuleVersionId); } catch(Exception e){ Console.WriteLine("null:"+e.GetType().Name); }
public class ProbeMarker {}
