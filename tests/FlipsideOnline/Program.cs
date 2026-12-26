using Flipside.Game;

if (args.Length is < 1 or > 2 || !int.TryParse(args[0], out int port) || port is < 1 or > 65535 ||
    (args.Length == 2 && args[1] != "results")) return 2;
TrackContent.LoadInstalled();
var endpoint = new Uri("ws://127.0.0.1:" + port + "/race");
if (args.Length == 1) OnlineChecks.Run(endpoint);
else OnlineChecks.CheckResults(endpoint);
return 0;
