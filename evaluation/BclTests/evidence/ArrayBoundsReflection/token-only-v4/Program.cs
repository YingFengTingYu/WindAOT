using System;
using System.Reflection;
foreach (var name in new[]{"GetLength","GetLowerBound","GetUpperBound"}) {
    var m=typeof(int[]).GetMethod(name,new[]{typeof(int)})!;
    Console.WriteLine($"{name}:{m.DeclaringType}:{m.GetParameters()[0].Name}:{m.HasMetadataToken()}:{m.MetadataToken>>24}");
}
