using WindEngine.Animation;
using WindEngine.Audio.Playback;
using WindEngine.Graphics.Drawing;

static class Program
{
    private static void Main()
    {
        float position = 0;
        Color tint = Color.Black;
        var point = System.Numerics.Vector2.Zero;
        var travel = Tween.To(new System.Numerics.Vector2(0, 5), new System.Numerics.Vector2(22, 27),
            x => point = x, 2.0, Ease.InOutQuad);
        var curve = Ease.CubicBezier(0.25f, 0.1f, 0.25f, 1f);
        var slide = Tween.To(-10f, 150f, x => position = x, 2.0, curve);
        var fade = Tween.To(Color.Black, new Color(255, 180, 37, 64), x => tint = x, 2, Ease.SmoothStep);
        for (int frame = 0; frame <= 120; ++frame)
        {
            double t = frame / 60.0;
            slide.Sample(t);
            fade.Sample(t);
            travel.Sample(t);
            if (frame % 12 == 0)
            {
                Console.WriteLine((int)(position * 100));
                Console.WriteLine((int)(point.LengthSquared() * 4));
                Console.WriteLine((tint.Red << 24) | (tint.Green << 16) | (tint.Blue << 8) | tint.Alpha);
                GC.Collect();
            }
        }
        Console.WriteLine((int)(Ease.Evaluate(0, 2, 1.25, 4, 1024, Ease.OutBounce) * 10));
        Console.WriteLine((int)(Ease.InOutSine(0.25f) * 10000));
        Console.WriteLine((int)(SoundPitch.GetPlaybackRate(7, 44100) * 10000));
        try { slide.Sample(-1.0); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("invalid time"); }
    }
}
