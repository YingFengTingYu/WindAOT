using System;
using System.Reflection;
using System.Linq;
foreach (var a in new[]{typeof(Program).Assembly, typeof(string).Assembly, typeof(Enumerable).Assembly})
{
    var m=a.ManifestModule;
    Console.WriteLine(a.GetName().Name + ":" + a.Modules.Count() + ":" + a.GetLoadedModules().Length + ":" + a.GetLoadedModules(true).Length + ":" + a.GetModules().Length);
    Console.WriteLine(a.Modules.Single().Equals(m) + ":" + a.GetLoadedModules(false)[0].Equals(m) + ":" + a.GetModules(true)[0].Equals(m));
}
Assembly? missing=null;
try { Console.WriteLine(missing!.Modules.Count()); } catch (NullReferenceException) { Console.WriteLine("null-modules"); }
try { Console.WriteLine(missing!.GetLoadedModules().Length); } catch (NullReferenceException) { Console.WriteLine("null-loaded"); }
