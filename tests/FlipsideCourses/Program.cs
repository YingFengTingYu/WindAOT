using System.Buffers.Binary;
using System.Security.Cryptography;
using Flipside.Game;
using Flipside.Game.Racing;

// The native process receives only the course and the two input bytes per tick.
// Expected results stay in the verifier, outside this application.
if (args.Length != 2 || !int.TryParse(args[0], out int course) || course is < 2 or > 15)
    return 2;
byte[] commands = File.ReadAllBytes(args[1]);
if (commands.Length == 0 || commands.Length % 2 != 0) return 2;

TrackContent.LoadInstalled();
using var session = new RaceSession(course, true, 37, laps: 3);
using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
for (int offset = 0; offset < commands.Length; offset += 2)
{
    if (session.Finished) throw new InvalidDataException("Race ended before the last input.");
    session.Tick(commands[offset], commands[offset + 1]);
    for (int player = 0; player < session.CarCount; ++player)
        Sample(digest, session.Driver(player));
    session.DrainAudio(static _ => { });
}

if (!session.Finished) throw new InvalidDataException("Race did not finish.");
Console.WriteLine(session.Frame);
Console.WriteLine(session.Winner);
Console.WriteLine(session.LevelScore);
Console.WriteLine(session.Checksum().ToString("X8"));
Console.WriteLine(Convert.ToHexString(digest.GetHashAndReset()));
return 0;

// Pack one car into a single 336-byte record in the fixture's wire format.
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
