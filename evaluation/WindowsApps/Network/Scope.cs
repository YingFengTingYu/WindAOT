using System;
using System.Net;

if (IPAddress.Parse("fe80::1%7").ScopeId != 7 || IPAddress.Parse("::1").ScopeId != 0)
    throw new InvalidOperationException("Unexpected numeric IPv6 scope.");
try
{
    IPAddress.Parse("fe80::1%WindAOT-local-interface");
    throw new InvalidOperationException("Silently dropped a named IPv6 scope.");
}
catch (PlatformNotSupportedException)
{
    Console.WriteLine("PASS numeric scope and explicit named-scope refusal");
}
