namespace WindAOT.Managed;

// Scalar implementations for targets without .NET SIMD intrinsics.
internal struct Vec2(float x, float y)
{
    public float X = x;
    public float Y = y;

    public Vec2(float value) : this(value, value) { }
    public static Vec2 Zero => default;
    public static Vec2 Min(Vec2 a, Vec2 b) =>
        new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y));
    public static Vec2 Max(Vec2 a, Vec2 b) =>
        new(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));
    public static Vec2 Abs(Vec2 a) =>
        new(MathF.Abs(a.X), MathF.Abs(a.Y));
    public static Vec2 Clamp(Vec2 a, Vec2 b, Vec2 c) =>
        new(MathF.Min(MathF.Max(a.X, b.X), c.X), MathF.Min(MathF.Max(a.Y, b.Y), c.Y));
    public static Vec2 Transform(Vec2 v, Matrix m) =>
        new(v.X * m.M11 + v.Y * m.M21 + m.M31, v.X * m.M12 + v.Y * m.M22 + m.M32);
    public static bool operator ==(Vec2 a, Vec2 b) => a.X == b.X && a.Y == b.Y;
    public static bool operator !=(Vec2 a, Vec2 b) => !(a == b);
    public override readonly bool Equals(object? value) => value is Vec2 b && this == b;
    public override readonly int GetHashCode() => HashCode.Combine(X, Y);
    public static Vec2 One => new(1);
    public static Vec2 UnitX => new(1, 0);
    public static Vec2 UnitY => new(0, 1);
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(Vec2 a, Vec2 b) => new(a.X * b.X, a.Y * b.Y);
    public static Vec2 operator *(Vec2 a, float b) => new(a.X * b, a.Y * b);
    public static Vec2 operator *(float a, Vec2 b) => b * a;
    public static Vec2 operator /(Vec2 a, float b) => new(a.X / b, a.Y / b);
    public static Vec2 operator /(Vec2 a, Vec2 b) => new(a.X / b.X, a.Y / b.Y);
    public static float Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    public static Vec2 Lerp(Vec2 a, Vec2 b, float t) => a * (1 - t) + b * t;
    public static Vec2 Normalize(Vec2 v) => v / v.Length();
    public static float Distance(Vec2 a, Vec2 b) => (a - b).Length();
    public static float DistanceSquared(Vec2 a, Vec2 b) => (a - b).LengthSquared();
    public readonly float LengthSquared() => Dot(this, this);
    public readonly float Length() => MathF.Sqrt(LengthSquared());
}

internal struct Vec3(float x, float y, float z)
{
    public float X = x;
    public float Y = y;
    public float Z = z;

    public Vec3(float value) : this(value, value, value) { }
    public static Vec3 Zero => default;
    public static Vec3 Min(Vec3 a, Vec3 b) =>
        new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Min(a.Z, b.Z));
    public static Vec3 Max(Vec3 a, Vec3 b) =>
        new(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y), MathF.Max(a.Z, b.Z));
    public static Vec3 Abs(Vec3 a) =>
        new(MathF.Abs(a.X), MathF.Abs(a.Y), MathF.Abs(a.Z));
    public static Vec3 Clamp(Vec3 a, Vec3 b, Vec3 c) =>
        new(MathF.Min(MathF.Max(a.X, b.X), c.X), MathF.Min(MathF.Max(a.Y, b.Y), c.Y), MathF.Min(MathF.Max(a.Z, b.Z), c.Z));

    public static Vec3 One => new(1);
    public static Vec3 UnitX => new(1, 0, 0);
    public static Vec3 UnitY => new(0, 1, 0);
    public static Vec3 UnitZ => new(0, 0, 1);
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(Vec3 a, Vec3 b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
    public static Vec3 operator *(Vec3 a, float b) => new(a.X * b, a.Y * b, a.Z * b);
    public static Vec3 operator *(float a, Vec3 b) => b * a;
    public static Vec3 operator /(Vec3 a, float b) => new(a.X / b, a.Y / b, a.Z / b);
    public static Vec3 operator /(Vec3 a, Vec3 b) => new(a.X / b.X, a.Y / b.Y, a.Z / b.Z);
    public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static Vec3 Lerp(Vec3 a, Vec3 b, float t) => a * (1 - t) + b * t;
    public static Vec3 Normalize(Vec3 v) => v / v.Length();
    public static float Distance(Vec3 a, Vec3 b) => (a - b).Length();
    public static float DistanceSquared(Vec3 a, Vec3 b) => (a - b).LengthSquared();
    public readonly float LengthSquared() => Dot(this, this);
    public readonly float Length() => MathF.Sqrt(LengthSquared());
}

internal struct Vec4(float x, float y, float z, float w)
{
    public float X = x;
    public float Y = y;
    public float Z = z;
    public float W = w;

    public Vec4(float value) : this(value, value, value, value) { }
    public static Vec4 Zero => default;
    public static Vec4 Min(Vec4 a, Vec4 b) =>
        new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Min(a.Z, b.Z), MathF.Min(a.W, b.W));
    public static Vec4 Max(Vec4 a, Vec4 b) =>
        new(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y), MathF.Max(a.Z, b.Z), MathF.Max(a.W, b.W));
    public static Vec4 Abs(Vec4 a) =>
        new(MathF.Abs(a.X), MathF.Abs(a.Y), MathF.Abs(a.Z), MathF.Abs(a.W));
    public static Vec4 Clamp(Vec4 a, Vec4 b, Vec4 c) =>
        new(MathF.Min(MathF.Max(a.X, b.X), c.X), MathF.Min(MathF.Max(a.Y, b.Y), c.Y), MathF.Min(MathF.Max(a.Z, b.Z), c.Z), MathF.Min(MathF.Max(a.W, b.W), c.W));
    public Vec4(Vec3 xyz, float value) : this(xyz.X, xyz.Y, xyz.Z, value) { }
    public static Vec4 One => new(1);
    public static Vec4 UnitX => new(1, 0, 0, 0);
    public static Vec4 UnitY => new(0, 1, 0, 0);
    public static Vec4 UnitZ => new(0, 0, 1, 0);
    public static Vec4 UnitW => new(0, 0, 0, 1);
    public static Vec4 operator +(Vec4 a, Vec4 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);
    public static Vec4 operator -(Vec4 a, Vec4 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W);
    public static Vec4 operator -(Vec4 a) => new(-a.X, -a.Y, -a.Z, -a.W);
    public static Vec4 operator *(Vec4 a, Vec4 b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z, a.W * b.W);
    public static Vec4 operator *(Vec4 a, float b) => new(a.X * b, a.Y * b, a.Z * b, a.W * b);
    public static Vec4 operator *(float a, Vec4 b) => b * a;
    public static Vec4 operator /(Vec4 a, float b) => new(a.X / b, a.Y / b, a.Z / b, a.W / b);
    public static Vec4 operator /(Vec4 a, Vec4 b) => new(a.X / b.X, a.Y / b.Y, a.Z / b.Z, a.W / b.W);
    public static float Dot(Vec4 a, Vec4 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
    public static Vec4 Lerp(Vec4 a, Vec4 b, float t) => a * (1 - t) + b * t;
    public static Vec4 Normalize(Vec4 v) => v / v.Length();
    public static float Distance(Vec4 a, Vec4 b) => (a - b).Length();
    public static float DistanceSquared(Vec4 a, Vec4 b) => (a - b).LengthSquared();
    public readonly float LengthSquared() => Dot(this, this);
    public readonly float Length() => MathF.Sqrt(LengthSquared());
}
