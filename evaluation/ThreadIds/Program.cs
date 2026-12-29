using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read() => Environment.CurrentManagedThreadId;

    static int Sample()
    {
        int id = Read();
        if (id <= 0 || id != Thread.CurrentThread.ManagedThreadId || Read() != id)
            throw new Exception("current thread mismatch");
        return id;
    }

    static void Main()
    {
        int main = Sample();
        int worker = 0;
        var thread = new Thread(() => worker = Sample());
        int expected = thread.ManagedThreadId;
        thread.Start();
        if (!thread.Join(10000) || worker == main || worker != expected || worker != thread.ManagedThreadId || main != Sample())
            throw new Exception("worker identity");
        Console.WriteLine("Thread IDs match and remain stable");

        var getter = typeof(Environment).GetProperty(nameof(Environment.CurrentManagedThreadId))!.GetMethod!;
        if ((int)getter.Invoke(null, null)! != main || getter.CreateDelegate<Func<int>>()() != main)
            throw new Exception("indirect identity");
        Console.WriteLine("Reflected and delegated IDs match");
    }
}
