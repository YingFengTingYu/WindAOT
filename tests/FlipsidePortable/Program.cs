using Flipside.Game.Racing;
using Flipside.Network;

internal static class Program
{
    private static void Raw(Fix value)
    {
        Console.WriteLine((long)(value.Raw >> 64));
        Console.WriteLine((ulong)value.Raw);
    }

    private static void PacketBytes(PacketKind kind)
    {
        Span<byte> storage = stackalloc byte[18];
        var bytes = storage.Slice(1);
        var packet = new Packet(kind, unchecked((int)0x89452301), 0xcafef001, 1, 3, 0x7e50ac62);
        int count = packet.Write(bytes);
        Console.WriteLine(count);
        for (int i = 0; i < count; ++i) Console.WriteLine((int)bytes[i]);
        if (!Packet.TryRead(bytes.Slice(0, count), out var decoded)) throw new InvalidOperationException();
        Console.WriteLine((int)decoded.Kind);
        Console.WriteLine(decoded.Tick);
        Console.WriteLine(decoded.Value);
        Console.WriteLine((int)decoded.First);
        Console.WriteLine((int)decoded.Second);
        Console.WriteLine(decoded.Extra);
        if (Packet.TryRead(bytes.Slice(0, count - 1), out _)) throw new InvalidOperationException();
        if (Packet.TryRead(bytes.Slice(0, count + 1), out _)) throw new InvalidOperationException();
    }

    private static void Hello(bool hosting)
    {
        Span<byte> scratch = stackalloc byte[Wire.PacketCapacity + 1];
        Span<byte> bytes = scratch.Slice(1);
        RaceSetup? setup = hosting ? new RaceSetup(0x8137fe12, 7, 2) : null;
        int size = Wire.WriteHello(bytes, "test_ROOM-63", setup);
        var message = bytes.Slice(0, size);
        for (int i = 0; i < size; ++i) Console.WriteLine((int)message[i]);
        if (Wire.ReadHello(message, out var room, out var received).HasValue ||
            room != "test_ROOM-63" || received.HasValue != hosting) throw new InvalidOperationException();
        if (received.HasValue)
        {
            Console.WriteLine(received.Value.Seed);
            Console.WriteLine((int)received.Value.Track);
            Console.WriteLine((int)received.Value.Laps);
        }
        message[1] ^= 1;
        if (Wire.ReadHello(message, out _, out _).GetValueOrDefault() != LockstepErrorCode.VersionMismatch)
            throw new InvalidOperationException();
        message[1] ^= 1;
        message[size - 1] = 0xff;
        if (Wire.ReadHello(message, out _, out _).GetValueOrDefault() != LockstepErrorCode.InvalidPacket)
            throw new InvalidOperationException();
    }

    private static void Arithmetic()
    {
        for (int i = -12; i <= 12; ++i)
        {
            Fix angle = FixMath.PI * i / 9;
            Raw(FixMath.Sin(angle));
            Raw(FixMath.Cos(angle));
            Raw(FixMath.Sqrt(i * i + 9));
            var left = Fix.FromRaw(((Int128)i << 97) + 37);
            var right = Fix.FromRaw(((Int128)(i + 17) << 58) - 19);
            Raw(left * right);
            Raw(left / right);
            Raw(left % right);
        }
    }

    private static void Drop()
    {
        var box = new b2AABB { lowerBound = new b2Vec2(-30, -30), upperBound = new b2Vec2(30, 30) };
        var world = new b2World(box, new b2Vec2(0, -9), false);
        var ground = world.CreateBody(new b2BodyDef { position = new b2Vec2(0, -1) });
        var platform = new b2PolygonDef { friction = 0.4 };
        platform.SetAsBox(18, 1);
        ground.CreateShape(platform);
        var ball = world.CreateBody(new b2BodyDef { position = new b2Vec2(-2, 4) });
        ball.CreateShape(new b2CircleDef { radius = 0.75, density = 2, friction = 0.25, restitution = 0.3 });
        ball.SetMassFromShapes();
        ball.SetLinearVelocity(new b2Vec2(3, -1));
        Fix step = Fix.One / 60;
        for (int frame = 0; frame < 180; ++frame)
        {
            world.Step(step, 8);
            var p = ball.GetPosition();
            Raw(p.x);
            Raw(p.y);
            if (frame % 20 == 0) GC.Collect();
        }
    }

    private static void Main()
    {
        for (int kind = (int)PacketKind.Welcome; kind <= (int)PacketKind.Rematch; ++kind)
            PacketBytes((PacketKind)kind);
        Hello(false);
        Hello(true);
        Arithmetic();
        Drop();
    }
}
