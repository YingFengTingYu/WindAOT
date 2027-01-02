using System.Reflection;
using System.Linq;
const BindingFlags pub=BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static;
static string Rows(IEnumerable<MemberInfo> items)=>string.Join("|",items.Select(m=>m.Name+":"+m.DeclaringType!.Name).OrderBy(x=>x,StringComparer.Ordinal));
void Check(Type type, BindingFlags f) {
 Console.WriteLine(type.Name+":"+f+":mixed:"+Rows(type.GetMember("*",f)));
 Console.WriteLine(type.Name+":"+f+":all:"+Rows(type.GetMembers(f)));
 Console.WriteLine(type.Name+":"+f+":method-match:"+(Rows(type.GetMembers(f).OfType<MethodInfo>())==Rows(type.GetMethods(f))));
 Console.WriteLine(type.Name+":"+f+":equal:"+type.GetMember("*",f).All(m=>type.GetMembers(f).Contains(m)));
}
Check(typeof(Base),pub);
Check(typeof(Derived),pub);
Check(typeof(Hidden),pub);
Check(typeof(Derived),pub|BindingFlags.DeclaredOnly);
Check(typeof(Generic<>),pub);
Check(typeof(Generic<int>),pub);
Check(typeof(IThing),pub);
Console.WriteLine("named:"+Rows(typeof(Derived).GetMember("ToString",pub)));
Console.WriteLine("named-inherited:"+Rows(typeof(Base).GetMember("GetType",pub)));
Console.WriteLine("invoke:"+typeof(Derived).GetMember("ToString",pub).OfType<MethodInfo>().Single().Invoke(new Derived(),null));
public class Base {public int Field; public int Foo()=>1; }
public class Derived : Base { public override string ToString()=>"derived"; public int Bar()=>2; }
public class Hidden : Base { public new string ToString()=>"hidden"; }
public class Generic<T> { public T? Value; public void Foo(T t){} }
public interface IThing {void Foo();}
