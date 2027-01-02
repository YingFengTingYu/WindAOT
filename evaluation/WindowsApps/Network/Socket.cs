using System;
using System.Net;
using System.Net.Sockets;

// Both endpoints belong to this process. A sandbox denial is a test failure.
using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
receiver.ReceiveTimeout = 5000;
receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
sender.Bind(new IPEndPoint(IPAddress.Loopback, 0));
byte[] message = [0, 1, 127, 128, 255];
byte[] data = new byte[32];
EndPoint origin = new IPEndPoint(IPAddress.Any, 0);
if (sender.SendTo(message, receiver.LocalEndPoint!) != message.Length ||
    receiver.ReceiveFrom(data, ref origin) != message.Length ||
    !origin.Equals(sender.LocalEndPoint) || !message.AsSpan().SequenceEqual(data.AsSpan(0, message.Length)))
    throw new InvalidOperationException("Wrong datagram or source endpoint.");
Console.WriteLine("PASS UDP loopback");
