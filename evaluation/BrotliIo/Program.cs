using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
if (args.Length != 4 || !int.TryParse(args[3], out int parameter)) return 2;
byte[] input = File.ReadAllBytes(args[1]);
byte[] result;
int length;
if (args[0] == "encode")
{
    result = new byte[BrotliEncoder.GetMaxCompressedLength(input.Length)];
    if (!BrotliEncoder.TryCompress(input, result, out length, parameter, 22)) return 3;
}
else if (args[0] == "decode")
{
    result = new byte[parameter];
    if (!BrotliDecoder.TryDecompress(input, result, out length)) return 4;
}
else return 2;
File.WriteAllBytes(args[2], result.AsSpan(0, length));
Console.WriteLine(length);
return 0;
