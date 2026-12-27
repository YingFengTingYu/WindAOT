using System.Globalization;
using Acornima;
using Acornima.Ast;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

var parser = new Parser();
var array = (ArrayExpression)parser.ParseExpression("[one,, [two, three], 4]");
Console.WriteLine(array.Elements.Count);
Console.WriteLine(((Identifier)array.Elements[0]!).Name);
Console.WriteLine(array.Elements[1] is null);
var inner = (ArrayExpression)array.Elements[2]!;
Console.WriteLine(inner.Start);
Console.WriteLine(((Identifier)inner.Elements[1]!).Name);
Console.WriteLine(((Literal)array.Elements[3]!).Raw);
var assignment = (AssignmentExpression)parser.ParseExpression("[a, [b]] = values");
Console.WriteLine(assignment.Left.TypeText);
Console.WriteLine(((Identifier)assignment.Right).Name);
