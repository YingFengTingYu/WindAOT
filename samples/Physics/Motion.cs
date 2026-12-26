namespace Physics;

public static class Motion
{
    private static int frame = 100;

    [System.Runtime.InteropServices.DllImport("__Internal", EntryPoint = "sample_force",
        CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern float Force(int direction, int frameNumber);

    public static int Simulate(ref float position, ref float velocity, int direction, float seconds) =>
        Step(ref position, ref velocity, Force(direction, frame), seconds);

    public static int Step(ref float position, ref float velocity, float acceleration, float seconds)
    {
        if (seconds < 0) throw new ArgumentOutOfRangeException();
        velocity += acceleration * seconds;
        position += velocity * seconds;
        return ++frame;
    }

    public static unsafe int WeightedSum(short* values, int count)
    {
        int sum = 0;
        for (int i = 0; i < count; i++) sum += (i + 1) * values[i];
        return sum;
    }
}
