public struct Packet { public int Value; }
public struct Replacement { public int Value; }

public ref struct Writer
{
    public int Send(Replacement value) => value.Value + 100;
    public int Send(int value) => value + 20;
    public int Gone(Replacement value) => value.Value + 200;
    public static int Format(Replacement value) => value.Value + 300;
}
