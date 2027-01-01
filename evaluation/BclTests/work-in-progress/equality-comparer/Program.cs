using System; using System.Collections.Generic;
var cmp=EqualityComparer<int>.Create((x,y)=>(x%10)==(y%10),x=>x%10);
IEqualityComparer<int> icmp=cmp;
Console.WriteLine($"delegate:{cmp.Equals(2,12)}:{cmp.Equals(2,13)}:{cmp.GetHashCode(12)}:{icmp.Equals(7,17)}:{icmp.GetHashCode(17)}");
ReadOnlySpan<int> span=new[]{1,2,3}; Console.WriteLine($"span:{span.Contains(12,cmp)}:{span.Contains(15,cmp)}");
var noHash=EqualityComparer<int>.Create((x,y)=>false);Console.WriteLine($"false:{noHash.Equals(4,4)}:{span.Contains(2,noHash)}");
try{_=noHash.GetHashCode(3);}catch(NotSupportedException){Console.WriteLine("missing-hash:not-supported");}
try{_=EqualityComparer<int>.Create(null!);}catch(ArgumentNullException e){Console.WriteLine("null-equals:"+e.ParamName);}
var key=EqualityComparer<string>.Create<int>(s=>s.Length);Console.WriteLine($"key:{key.Equals("abc","xyz")}:{key.Equals("a","ab")}:{key.GetHashCode("zz")}");
var keyCI=EqualityComparer<string>.Create<string>(s=>s,StringComparer.OrdinalIgnoreCase);Console.WriteLine($"key-ignorecase:{keyCI.Equals("abc","ABC")}:{keyCI.Equals("abc","def")}:{keyCI.GetHashCode("abc")==keyCI.GetHashCode("ABC")}");
