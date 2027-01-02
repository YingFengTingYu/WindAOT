using System.Reflection;
using System.Linq;
void Check(string label,Array a) {
 var t=a.GetType();
 Console.WriteLine(label+":"+t+":"+a.Rank);
 foreach(var n in new[]{"GetLength","GetLowerBound","GetUpperBound"}) {
   var m=t.GetMethod(n,new[]{typeof(int)})!;
   Console.WriteLine(n+":"+m.DeclaringType+":"+m.GetParameters()[0].Name+":"+m.HasMetadataToken()+":"+(m.MetadataToken>>24).ToString("X2"));
   for(int d=0;d<a.Rank;d++) Console.WriteLine("dim"+d+":"+m.Invoke(a,new object[]{d}));
   try{m.Invoke(a,new object[]{a.Rank});}catch(TargetInvocationException e){Console.WriteLine("bad:"+e.InnerException!.GetType().Name);}
   Console.WriteLine("mixed:"+t.GetMember(n).Any(x=>x==m));
   Console.WriteLine("methods:"+t.GetMethods().Any(x=>x==m));
   Console.WriteLine("declared:"+t.GetMethod(n,BindingFlags.Instance|BindingFlags.Public|BindingFlags.DeclaredOnly));
 }
 // Exact property root: Array.Length is normal BCL metadata, not a synthetic method.
 Console.WriteLine("length:"+typeof(Array).GetProperty("Length")!.GetValue(a));
}
Check("vector",new int[3]);
Check("nonzero",Array.CreateInstance(typeof(char),new[]{4},new[]{-2}));
Check("rank2",Array.CreateInstance(typeof(int),new[]{3,4},new[]{-1,2}));
