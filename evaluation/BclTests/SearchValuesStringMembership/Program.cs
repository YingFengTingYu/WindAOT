using System;
using System.Buffers;

static void Check(string tag, string?[] values, SearchValues<string> set)
{
    Span<string> span = values!; ReadOnlySpan<string> ro = span;
    Console.WriteLine($"{tag}:{span.IndexOfAny(set)}:{span.LastIndexOfAny(set)}:{span.IndexOfAnyExcept(set)}:{span.LastIndexOfAnyExcept(set)}:{span.ContainsAny(set)}:{span.ContainsAnyExcept(set)}");
    Console.WriteLine($"ro:{ro.IndexOfAny(set)}:{ro.LastIndexOfAny(set)}:{ro.IndexOfAnyExcept(set)}:{ro.LastIndexOfAnyExcept(set)}:{ro.ContainsAny(set)}:{ro.ContainsAnyExcept(set)}");
}
string?[] values = {null,"abcX","abc","z","ABC",null};
var ordinal=SearchValues.Create(new[]{"abc","z"},StringComparison.Ordinal);
var insensitive=SearchValues.Create(new[]{"abc","z"},StringComparison.OrdinalIgnoreCase);
Check("ordinal",values,ordinal); Check("ignorecase",values,insensitive);
Check("empty-span",Array.Empty<string>(),ordinal); Check("empty-set",values,SearchValues.Create(Array.Empty<string>(),StringComparison.Ordinal));
Check("no-match",new[]{"ABC","abcX"},ordinal); Check("all-match",new[]{"ABC","z"},insensitive);
Console.WriteLine($"substring:{"XABCY".AsSpan().IndexOfAny(insensitive)}:{"XABCY".AsSpan().IndexOfAny(ordinal)}");
try { _ = ((ReadOnlySpan<string>)values!).IndexOfAny((SearchValues<string>)null!); } catch (ArgumentNullException e) { Console.WriteLine("null-set:"+e.ParamName); }
