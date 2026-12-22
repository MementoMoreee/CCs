using MineLauncher.Services;
using MineLauncherRelay;

var port = RelayProtocol.DefaultPort;
if (args.Length > 0 && !int.TryParse(args[0], out port))
{
    Console.WriteLine("Использование: MineLauncherRelay [порт]   (по умолчанию 25600)");
    return 1;
}
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
await new RelayHub().RunAsync(port, cts.Token);
return 0;
