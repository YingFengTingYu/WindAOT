using System.Reflection;
using System.Collections.Generic;
class Custom : TypeDelegator
{
    public Custom() : base(typeof(int)) {}
    public override string Name => "Custom";
    public override bool IsConstructedGenericType => true;
    public override Type[] GenericTypeArguments => new[] { typeof(string), typeof(int) };
}
class Program
{
    static void Print(Type t) {
       Console.WriteLine(t.Name + ":" + t.IsConstructedGenericType + ":" + string.Join(",",t.GenericTypeArguments.Select(x => x.Name)));
    }
    static void Main() {
       Print(typeof(List<int>)); Print(typeof(List<>)); Print(typeof(int)); Print(new Custom());
       Print(new TypeDelegator(typeof(List<int>))); Print(new TypeDelegator(typeof(int)));
       try { Print(null!); } catch(NullReferenceException) { Console.WriteLine("null:NRE"); }
    }
}
