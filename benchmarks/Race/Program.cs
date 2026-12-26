using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using Flipside.Game;
using Flipside.Game.Racing;

// The verifier owns expected values. No renderer, player files or online services.
if (args.Length != 3 || !int.TryParse(args[0], out int course) || course is < 2 or > 15)
    return 2;
byte[] commands = File.ReadAllBytes(args[1]);
int frames = commands.Length / 2;
if (frames == 0 || commands.Length % 2 != 0) return 2;

bool verify = args[2] == "verify";
bool cold = args[2] == "cold";
int warmup = 0;
if (!verify && !cold && (!int.TryParse(args[2], out warmup) || warmup < 0 || warmup >= frames))
    return 2;

TrackContent.LoadInstalled();
using var session = new RaceSession(course, true, 37, laps: 3);
using var digest = verify ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
long[] elapsed = new long[verify || cold ? 0 : frames - warmup];
for (int frame = 0; frame < (cold ? 1 : frames); ++frame)
{
    if (session.Finished) return 3;
    byte p1 = commands[2 * frame], p2 = commands[2 * frame + 1];
    long start = Stopwatch.GetTimestamp();
    session.Tick(p1, p2);
    long ticks = Stopwatch.GetTimestamp() - start;
    if (elapsed.Length != 0 && frame >= warmup) elapsed[frame - warmup] = ticks;
    if (digest != null)
        for (int player = 0; player < session.CarCount; ++player)
            Sample(digest, session.Driver(player));
    session.DrainAudio(static _ => { });
}

if (!cold && !session.Finished) return 3;
Console.Write("WAR1 ");
Console.Write(course);
Console.Write(" ");
Console.Write(args[2]);
Console.Write(" ");
Console.Write(session.Frame);
Console.Write(" ");
Console.Write(session.Winner);
Console.Write(" ");
Console.Write(session.LevelScore);
Console.Write(" ");
Console.Write(session.Checksum().ToString("X8"));
Console.Write(" ");
Console.Write(digest == null ? "-" : Convert.ToHexString(digest.GetHashAndReset()));
Console.Write(" ");
Console.Write(Stopwatch.Frequency);
foreach (long ticks in elapsed)
{
    Console.Write(" ");
    Console.Write(ticks);
}
Console.WriteLine();
return 0;

// Same 21 little-endian Q76.52 fields per car as tests/FlipsideCourses.
static void Sample(IncrementalHash digest, Car car)
{
    Span<byte> block = stackalloc byte[21 * 16];
    ReadBody(block, car.axle);
    ReadBody(block[96..], car.leftWheel);
    ReadBody(block[192..], car.rightWheel);
    BinaryPrimitives.WriteInt128LittleEndian(block[288..], car.lap.Raw);
    BinaryPrimitives.WriteInt128LittleEndian(block[304..], car.rank.Raw);
    BinaryPrimitives.WriteInt128LittleEndian(block[320..], car.nextGate.index.Raw);
    digest.AppendData(block);
}

static void ReadBody(Span<byte> record, b2Body part)
{
    var position = part.GetPosition();
    var speed = part.GetLinearVelocity();
    BinaryPrimitives.WriteInt128LittleEndian(record, position.x.Raw);
    BinaryPrimitives.WriteInt128LittleEndian(record[16..], position.y.Raw);
    BinaryPrimitives.WriteInt128LittleEndian(record[32..], part.GetAngle().Raw);
    BinaryPrimitives.WriteInt128LittleEndian(record[48..], speed.x.Raw);
    BinaryPrimitives.WriteInt128LittleEndian(record[64..], speed.y.Raw);
    BinaryPrimitives.WriteInt128LittleEndian(record[80..], part.GetAngularVelocity().Raw);
}
