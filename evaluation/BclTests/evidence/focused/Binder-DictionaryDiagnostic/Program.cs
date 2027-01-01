using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Binder.Tests;
using System.Reflection;
IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection().Build();
config["Key:0"]="NewValue";
var dict = new Dictionary<string,string[]>() { {"Key",new[]{"InitialValue"}} };
try { config.Bind(dict, o=>o.ErrorOnUnknownConfiguration=true); Console.WriteLine("BIND "+string.Join(",",dict["Key"])); } catch(Exception ex) { Console.WriteLine("BINDFAIL "+ex); }
try {
 Type iface = typeof(IDictionary<string,string[]>);
 var m=iface.GetMethod("TryGetValue")!;
 object?[] args2 = {"Key",null};
 Console.WriteLine("REFLECT "+m.Invoke(dict,args2)+" "+string.Join(",",(string[])args2[1]!));
 iface.GetProperty("Item")!.SetValue(dict,new[]{"Replacement"},new object[]{"Key"});
 Console.WriteLine("SET "+string.Join(",",dict["Key"]));
} catch(Exception ex) {Console.WriteLine("REFLECTFAIL "+ex);}
