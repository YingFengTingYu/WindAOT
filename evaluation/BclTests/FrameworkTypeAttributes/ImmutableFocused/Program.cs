using System.Collections.Immutable.Tests;
var list = new ImmutableListTest();
var set = new ImmutableSortedSetTest();
var debuggerProxy = new ImmutableSortedSetBuilderDebuggerProxyTest();
(string name,Action test)[] tests = [
(nameof(list.RandomOperationsTest),list.RandomOperationsTest),
(nameof(list.AddRangeBalanceTest),list.AddRangeBalanceTest),
(nameof(list.InsertBalanceTest),list.InsertBalanceTest),
(nameof(list.InsertRangeRandomBalanceTest),list.InsertRangeRandomBalanceTest),
(nameof(set.ExceptTest),set.ExceptTest),
(nameof(set.UnionTest),set.UnionTest),
(nameof(set.IntersectTest),set.IntersectTest),
(nameof(set.SymmetricExceptTest),set.SymmetricExceptTest),
(nameof(debuggerProxy.DoesNotCacheContents),debuggerProxy.DoesNotCacheContents)];
int failures=0;
foreach (var (name,test) in tests)
{
    try { test(); Console.WriteLine("PASS "+name); }
    catch(Exception e) { failures++; Console.WriteLine("FAIL "+name+" "+e.GetType().FullName+" "+e.Message); }
}
return failures==0?0:1;
