namespace WindAOT.Managed;

// Row vectors with translation in row three, as in System.Numerics.
internal struct Matrix(float a, float b, float c, float d, float e, float f)
{
    public float M11 = a, M12 = b, M21 = c, M22 = d, M31 = e, M32 = f;
    public static Matrix Identity => new(1, 0, 0, 1, 0, 0);
    public readonly bool IsIdentity => M11 == 1 && M22 == 1 && M12 == 0 && M21 == 0 && M31 == 0 && M32 == 0;
    public readonly float GetDeterminant() => M11 * M22 - M12 * M21;

    public static Matrix CreateScale(float x, float y) => new(x, 0, 0, y, 0, 0);
    public static Matrix CreateScale(float scale) => CreateScale(scale, scale);
    public static Matrix CreateScale(Vec2 s) => CreateScale(s.X, s.Y);
    public static Matrix CreateScale(float x, float y, Vec2 center) =>
        new(x, 0, 0, y, center.X * (1 - x), center.Y * (1 - y));
    public static Matrix CreateScale(float scale, Vec2 center) => CreateScale(scale, scale, center);
    public static Matrix CreateScale(Vec2 s, Vec2 center) => CreateScale(s.X, s.Y, center);
    public static Matrix CreateTranslation(float x, float y) => new(1, 0, 0, 1, x, y);
    public static Matrix CreateTranslation(Vec2 v) => CreateTranslation(v.X, v.Y);

    public static Matrix CreateSkew(float x, float y) => CreateSkew(x, y, default);
    public static Matrix CreateSkew(float x, float y, Vec2 center)
    {
        float tx = MathF.Tan(x), ty = MathF.Tan(y);
        return new Matrix(1, ty, tx, 1, -center.Y * tx, -center.X * ty);
    }

    public static Matrix CreateRotation(float angle) => CreateRotation(angle, default);
    public static Matrix CreateRotation(float angle, Vec2 center)
    {
        angle = MathF.IEEERemainder(angle, MathF.Tau);
        const float epsilon = MathF.PI / 180000f;
        float c, s;
        if (MathF.Abs(angle) < epsilon) { c = 1; s = 0; }
        else if (MathF.Abs(angle - MathF.PI * .5f) < epsilon) { c = 0; s = 1; }
        else if (MathF.Abs(angle + MathF.PI * .5f) < epsilon) { c = 0; s = -1; }
        else if (MathF.Abs(angle) > MathF.PI - epsilon) { c = -1; s = 0; }
        else { c = MathF.Cos(angle); s = MathF.Sin(angle); }
        return new Matrix(c, s, -s, c, center.X * (1 - c) + center.Y * s, center.Y * (1 - c) - center.X * s);
    }

    public static Matrix operator *(Matrix x, Matrix y) => new(
        x.M11 * y.M11 + x.M12 * y.M21, x.M11 * y.M12 + x.M12 * y.M22,
        x.M21 * y.M11 + x.M22 * y.M21, x.M21 * y.M12 + x.M22 * y.M22,
        x.M31 * y.M11 + x.M32 * y.M21 + y.M31, x.M31 * y.M12 + x.M32 * y.M22 + y.M32);

    public static bool Invert(Matrix m, out Matrix inverse)
    {
        float det = m.GetDeterminant();
        if (MathF.Abs(det) < float.Epsilon)
        {
            inverse = new Matrix(float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN);
            return false;
        }
        float factor = 1 / det;
        inverse = new Matrix(m.M22 * factor, -m.M12 * factor, -m.M21 * factor, m.M11 * factor,
            (m.M21 * m.M32 - m.M31 * m.M22) * factor, (m.M31 * m.M12 - m.M11 * m.M32) * factor);
        return true;
    }
}
