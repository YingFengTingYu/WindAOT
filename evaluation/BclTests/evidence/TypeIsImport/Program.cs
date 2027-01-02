using System;
using System.Runtime.InteropServices;
using System.Reflection;
foreach (var t in new[]{typeof(ImportedContract), typeof(PlainInterface), typeof(PlainClass),typeof(string),typeof(int),typeof(ImportedContract[]), typeof(PlainClass).MakeArrayType(),typeof(System.Collections.Generic.List<>),typeof(System.Collections.Generic.List<ImportedContract>)})
    Console.WriteLine(t.Name+":"+t.IsImport+":"+((t.Attributes & TypeAttributes.Import)!=0)+":"+t.GetTypeInfo().IsImport);
[ComImport,Guid("00000000-0000-0000-0000-000000000001"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ImportedContract {}
interface PlainInterface {}
class PlainClass {}
