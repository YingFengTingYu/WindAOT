using System.Reflection;
void Try(string key,Func<object?> f){try{Console.WriteLine(key+":"+(f()?.ToString()??"null"));}catch(Exception ex){Console.WriteLine(key+":"+ex.GetType().Name);}}
foreach (var t in new[]{typeof(byte[]),typeof(int[,]),typeof(char).MakeArrayType(1),typeof(Type).MakeArrayType(32)}) {
 Console.WriteLine(t+":"+t.MetadataToken.ToString("X8")+":"+t.HasMetadataToken()+":"+t.GetArrayRank());
 Try("token",()=>t.GetMetadataToken());
}
Try("rank32-known",()=>Type.GetType("System.Type["+new string(',',31)+"]")?.GetConstructors().Length);
Try("rank32-static",()=>typeof(Type).MakeArrayType(32).GetConstructors().Length);
Try("rank43-known",()=>Type.GetType("System.Type["+new string(',',42)+"]"));
Try("rank43-missing",()=>Type.GetType("Nonexistent.Type["+new string(',',42)+"]"));
Try("rank43-throw",()=>Type.GetType("System.Type["+new string(',',42)+"]",true));
Try("rank33-jagged",()=>Type.GetType("System.Type["+new string(',',32)+"][]"));
Try("rank32-jagged",()=>Type.GetType("System.Type["+new string(',',31)+"][]"));
