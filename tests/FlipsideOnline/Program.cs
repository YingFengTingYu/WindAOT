using Flipside.Game;

if (args.Length < 1 || !int.TryParse(args[0], out int port) || port is < 1 or > 65535) return 2;
#if FLIPSIDE_LATENCY
if (args.Length == 3 && args[1] == "latency" && int.TryParse(args[2], out int rtt) && rtt is 0 or 50 or 100 or 200)
{
    TrackContent.LoadInstalled();
    OnlineChecks.CheckLatency(new Uri("ws://127.0.0.1:" + port + "/race"), rtt);
    return 0;
}
#endif
if (args.Length > 2 ||
    (args.Length == 2 && args[1] != "results")) return 2;
TrackContent.LoadInstalled();
var endpoint = new Uri("ws://127.0.0.1:" + port + "/race");
if (args.Length == 1) OnlineChecks.Run(endpoint);
else OnlineChecks.CheckResults(endpoint);
return 0;
