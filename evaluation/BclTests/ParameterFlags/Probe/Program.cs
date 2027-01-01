using System; using System.Reflection; using System.Runtime.InteropServices;
var m=typeof(FlagsFixture).GetMethod(nameof(FlagsFixture.Flags))!;
foreach(var p in m.GetParameters()) Console.WriteLine($"{p.Name}:{p.IsIn}:{p.IsOut}:{p.IsLcid}:{p.IsRetval}:{p.IsOptional}:{(int)p.Attributes}");
var ret=m.ReturnParameter; Console.WriteLine($"return:{ret.IsIn}:{ret.IsOut}:{ret.IsLcid}:{ret.IsRetval}:{ret.IsOptional}:{(int)ret.Attributes}");
try { ParameterInfo p=null!; _=p.IsIn; } catch(NullReferenceException) { Console.WriteLine("null-receiver"); }
public static class FlagsFixture { public static int Flags(int plain, [In] ref int both, out int output, in int input, [Optional] int optional, int lcid, int retval) { output=plain; return plain; } }
