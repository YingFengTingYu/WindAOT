public static class RvaProbe
{
    // The verifier places Data in an RVA section of a private assembly copy.
    // Audit can then detect whether this type initializer became reachable.
    public static byte Data;
    public static readonly string Unsupported = File.ReadAllText("never-run");

    public static int NoField() => 0;
    public static int Address() => Peek(ref Data);
    private static int Peek(ref byte value) => value;
}
