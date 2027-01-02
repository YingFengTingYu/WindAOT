using System.Reflection;
[AttributeUsage(AttributeTargets.Method, Inherited=true)]
public sealed class TestAttribute : Attribute {}
public abstract class Base {
    [Test] public virtual async Task<string> InheritedAsync() { await Task.Yield(); return "inherited"; }
    [Test] public virtual string InheritedSync() => "sync";
    [Test] public abstract string AbstractTest();
}
public sealed class Derived : Base {
    public override string AbstractTest() => "override";
    [Test] public string Direct() => "direct";
}
static class Program {
    static void Main() {
        foreach (var t in typeof(Program).Assembly.GetTypes().Where(t=>t.IsSubclassOf(typeof(Base)) && !t.IsAbstract)) {
            var obj=Activator.CreateInstance(t);
            foreach (var m in t.GetMethods(BindingFlags.Public|BindingFlags.Instance).Where(m=>m.IsDefined(typeof(TestAttribute), true)).OrderBy(m=>m.Name)) {
                var value=m.Invoke(obj,Array.Empty<object>());
                Console.WriteLine(m.Name+":"+(value is Task<string> task ? task.GetAwaiter().GetResult() : value));
            }
        }
    }
}
