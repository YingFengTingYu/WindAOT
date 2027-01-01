using System;
var local = typeof(System.Runtime.CompilerServices.IsExternalInit);
var bcl = typeof(object).Assembly.GetType("System.Runtime.CompilerServices.IsExternalInit", true)!;
Console.WriteLine($"identity:{local.FullName == bcl.FullName}:{local == bcl}:{local.Assembly == typeof(Program).Assembly}:{bcl.Assembly == typeof(object).Assembly}");
var instance = new Record { Value = 42 }; Console.WriteLine($"init:{instance.Value}");
public class Record { public int Value { get; init; } }
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
