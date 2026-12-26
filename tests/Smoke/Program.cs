using System;

static class Program
{
    static int Mix(int value, int rounds)
    {
        for (int i = 0; i < rounds; ++i)
            value = unchecked((value * 31) ^ (i << 3));
        return value;
    }

    static unsafe int Main()
    {
        int n = Mix(1234, 17);
        Console.WriteLine("WindAOT 编译测试");
        Console.WriteLine(n);
        Console.WriteLine(sizeof(nint));
        Console.WriteLine(BitConverter.IsLittleEndian);
        return n == 0 ? 1 : 0;
    }
}
