using System;
using Fixtures;

Console.WriteLine(Transform.Add(new Box<int>(40).Value));

class DeadInput
{
    public static string Unused() => "remove me";
}
