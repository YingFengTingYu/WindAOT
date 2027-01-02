using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// Restrict resolution to the standard local name. Never print the computer name.
if (string.IsNullOrWhiteSpace(Dns.GetHostName()))
    throw new InvalidOperationException("Empty host name.");
var addresses = Dns.GetHostAddresses("localhost", AddressFamily.InterNetwork);
if (addresses.Length == 0 || !Array.TrueForAll(addresses, IPAddress.IsLoopback))
    throw new InvalidOperationException("Expected local IPv4 results.");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
var asyncResults = await Dns.GetHostAddressesAsync("localhost", AddressFamily.InterNetwork, timeout.Token);
if (asyncResults.Length == 0 || !Array.TrueForAll(asyncResults, IPAddress.IsLoopback))
    throw new InvalidOperationException("Expected asynchronous local IPv4 results.");
Console.WriteLine("PASS local DNS");
