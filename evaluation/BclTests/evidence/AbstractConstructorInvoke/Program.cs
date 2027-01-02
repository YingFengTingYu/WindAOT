using System;
using System.Reflection;
void Try(string name,Func<object?> f) {try{Console.WriteLine(name+":"+f());}catch(Exception ex){Console.WriteLine(name+":"+ex.GetType().Name);}}
var ca=typeof(AbstractClass).GetConstructor(Type.EmptyTypes)!;
var cp=typeof(AbstractClass).GetConstructor(new[]{typeof(int)})!;
var cc=typeof(Concrete).GetConstructor(new[]{typeof(int)})!;
Try("abstract-empty",()=>ca.Invoke(null));
Try("abstract-invalid",()=>cp.Invoke(new object?[]{"bad"}));
Try("abstract-typed",()=>cp.Invoke(new object?[]{42}));
Try("abstract-flag",()=>ca.Invoke(BindingFlags.Default,null,null,null));
Try("concrete",()=>((Concrete)cc.Invoke(new object?[]{42})).Value);
Try("concrete-bad",()=>cc.Invoke(new object?[]{"bad"}));
Try("concrete-throws",()=>typeof(Throwing).GetConstructor(Type.EmptyTypes)!.Invoke(null));
Try("body calls",()=>AbstractClass.Calls);
abstract class AbstractClass {public static int Calls; public AbstractClass(){Calls++;} public AbstractClass(int n){Calls++;}}
sealed class Concrete {public int Value;public Concrete(int n){Value=n;}}
sealed class Throwing {public Throwing(){throw new InvalidOperationException();}}
