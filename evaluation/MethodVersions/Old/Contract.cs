public struct Packet { public int Value; }
public struct Retired { public int Value; }

public ref struct Writer
{
    public int Send(Packet value) => value.Value;
    public int Send(int value) => value + 20;
    public int Gone(Retired value) => value.Value;
    public int Removed(int value) => value;
    public static int Format(Packet value) => value.Value;
}
