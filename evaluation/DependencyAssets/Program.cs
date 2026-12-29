using System;
using System.Reflection;

// The SDK includes the provider in the runtime dependency list. There is no
// AssemblyRef: the only reference to its type is the assembly-qualified name.
var type = Type.GetType("RuntimeProvider.Startup, RuntimeProvider", throwOnError: true)!;
var method = type.GetRuntimeMethod("Start", Type.EmptyTypes)!;
if ((int)method.Invoke(null, null)! != 42) throw new Exception("provider result");
Console.WriteLine("runtime dependency passed");
