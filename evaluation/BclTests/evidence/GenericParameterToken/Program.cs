using System.Reflection;
using System.Linq;
void Dump(string label,Type type) {
 var t=type.GetTypeInfo();
 var token=t.MetadataToken;
 Console.WriteLine(label+":"+t.Name+":"+t.GenericParameterPosition+":"+t.HasMetadataToken()+":"+token.ToString("X8")+":"+t.GetMetadataToken().ToString("X8"));
}
var a=typeof(Generic<,>).GetGenericArguments();
Dump("type0",a[0]); Dump("type1",a[1]);
var b=typeof(Generic<,>).GetMethod("Foo")!.GetGenericArguments();
Dump("method0",b[0]); Dump("method1",b[1]);
var c=typeof(Other<>).GetGenericArguments()[0];
Dump("other",c);
Console.WriteLine("unique:"+new[]{a[0],a[1],b[0],b[1],c}.Select(t=>t.MetadataToken).Distinct().Count());
Console.WriteLine("same-type:"+ (typeof(Generic<,>).GetGenericArguments()[0].MetadataToken==a[0].MetadataToken));
Console.WriteLine("same-method:"+(typeof(Generic<,>).GetMethod("Foo")!.GetGenericArguments()[0].MetadataToken==b[0].MetadataToken));
public class Generic<T,U> {public void Foo<V,W>(){}}
public class Other<T> {}
