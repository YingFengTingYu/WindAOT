using System.Security.Cryptography;
using System.Xml.Linq;

var check = SHA256.HashData("abc"u8);
Console.WriteLine(Convert.ToHexString(check.AsSpan()));
using var state = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
state.AppendData("a"u8);
state.AppendData("bc"u8);
Span<byte> bytes = stackalloc byte[32];
Console.WriteLine(state.TryGetHashAndReset(bytes, out var count));
Console.WriteLine(count);
Console.WriteLine(CryptographicOperations.FixedTimeEquals(bytes, check));
Console.WriteLine(Convert.ToHexString(state.GetHashAndReset().AsSpan()));
Console.WriteLine(SHA256.HashData("hello"u8, bytes));
Console.WriteLine(Convert.ToHexString(bytes));
Console.WriteLine(new XElement("toast", new XAttribute("level", "one"), new XElement("text", "hello & <text>")).ToString(SaveOptions.DisableFormatting));
