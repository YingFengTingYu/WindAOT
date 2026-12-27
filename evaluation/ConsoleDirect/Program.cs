using System;
using System.Globalization;
using System.IO;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
// Exercise every .NET 11 Console.Write and Console.WriteLine signature.
char[] data = ['a', '中', '文', 'z'];
ReadOnlySpan<char> slice = data.AsSpan(1, 2);
object[] objects = ["thing", 2, 3, 4];
ReadOnlySpan<object> arguments = objects;
Console.WriteLine(Console.OutputEncoding.CodePage);
Console.WriteLine(ReferenceEquals(Console.OutputEncoding, Console.OutputEncoding));
Console.WriteLine(ReferenceEquals(Console.Out, TextWriter.Synchronized(Console.Out)));
Console.WriteLine(ReferenceEquals(Console.Error, TextWriter.Synchronized(Console.Error)));
Console.WriteLine("first line 中文 café \U0001f600");
Console.WriteLine();
Console.WriteLine(true);
Console.WriteLine('中');
Console.WriteLine(data);
Console.WriteLine(data, 1, 2);
Console.WriteLine(12.34m);
Console.WriteLine(12.34);
Console.WriteLine(0.125f);
Console.WriteLine(int.MinValue);
Console.WriteLine(uint.MaxValue);
Console.WriteLine(long.MinValue);
Console.WriteLine(ulong.MaxValue);
Console.WriteLine((object)"boxed 中文");
Console.WriteLine((string)null);
Console.WriteLine(slice);
Console.WriteLine("{0:D3}", 7);
Console.WriteLine("{1}/{0}", 7, 8);
Console.WriteLine("{2}/{1}/{0}", 7, 8, 9);
Console.WriteLine("{0}{1}{2}{3}", objects);
Console.WriteLine("{3}{2}{1}{0}", arguments);

Console.Write(false);
Console.Write('文');
Console.Write(data);
Console.Write(data, 1, 2);
Console.Write(12.34m);
Console.Write(12.34);
Console.Write(0.125f);
Console.Write(int.MinValue);
Console.Write(uint.MaxValue);
Console.Write(long.MinValue);
Console.Write(ulong.MaxValue);
Console.Write((object)"boxed 中文");
Console.Write("direct");
Console.Write(slice);
Console.Write("{0:D3}", 7);
Console.Write("{1}/{0}", 7, 8);
Console.Write("{2}/{1}/{0}", 7, 8, 9);
Console.Write("{0}{1}{2}{3}", objects);
Console.Write("{3}{2}{1}{0}", arguments);
Console.WriteLine();

// The static method and the writer must share the same encoder and newline.
Console.Out.Write('\ud83d');
Console.WriteLine('\ude00');
Action<string> write = Console.WriteLine;
write("delegate 中文");
Console.Error.Write("error 中文 ");
Console.Error.WriteLine("value {0:D2}", 5);
Console.Error.WriteLine(slice);
Console.Error.WriteLine("nested");
string nl = Console.Out.NewLine;
Console.Out.NewLine = "|";
Console.WriteLine("custom");
Console.Out.NewLine = nl;
Console.WriteLine("end");
Console.Out.Dispose();
Console.Error.Dispose();
Console.WriteLine("after dispose 中文");
Console.Error.WriteLine("still here 中文");
try { Console.WriteLine(data, -1, 1); }
catch (ArgumentOutOfRangeException e) { Console.WriteLine(e.ParamName); }
try { Console.WriteLine("test {1}", 0); }
catch (FormatException) { Console.WriteLine("format"); }
