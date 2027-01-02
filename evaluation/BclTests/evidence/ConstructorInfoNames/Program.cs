using System;
using System.Reflection;
Console.WriteLine(ConstructorInfo.ConstructorName);
Console.WriteLine(ConstructorInfo.TypeConstructorName);
Console.WriteLine(object.ReferenceEquals(ConstructorInfo.ConstructorName, ".ctor"));
Console.WriteLine(object.ReferenceEquals(ConstructorInfo.TypeConstructorName, ".cctor"));
foreach (var name in new[]{"ConstructorName", "TypeConstructorName"})
{
    var f=typeof(ConstructorInfo).GetField(name)!;
    Console.WriteLine(name+":"+f.GetValue(null)+":"+f.IsStatic+":"+f.IsInitOnly);
    Console.WriteLine(object.ReferenceEquals(f.GetValue(null),name=="ConstructorName"?ConstructorInfo.ConstructorName:ConstructorInfo.TypeConstructorName));
}
