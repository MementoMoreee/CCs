using Aurora;
using MineLauncher.Services;
using System.Net;
using System.Security.Cryptography;

static void Check(bool success, string name)
{
    if (!success) throw new Exception("Failed: " + name);
    Console.WriteLine("PASS " + name);
}

static async Task Reject(Func<Task> action, string reason)
{
    try { await action(); }
    catch (InvalidOperationException ex) when (ex.Message.Contains(reason))
    {
        Check(true, reason);
        return;
    }
    throw new Exception("Expected rejection: " + reason);
}

if (args.Contains("--downloads")) { await LauncherTests.Packs(true); return; }
if (args.Contains("--index")) { using var z = System.IO.Compression.ZipFile.OpenRead(args[1]); Console.WriteLine(PackStore.ReadPack(z).Label); return; }
if (args.Contains("--lan"))
{
    using var listener = new LanDiscovery();
    var seen = new TaskCompletionSource<LanGame>(TaskCreationOptions.RunContinuationsAsynchronously);
    listener.Found += g => { if (g.Motd == "AuroraTest") seen.TrySetResult(g); };
    listener.Start();
    using var sender = new System.Net.Sockets.UdpClient();
    sender.Client.SetSocketOption(System.Net.Sockets.SocketOptionLevel.IP,
        System.Net.Sockets.SocketOptionName.MulticastTimeToLive, 0);
    foreach (var port in new[] { 99999, 30123 })
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes($"[MOTD]AuroraTest[/MOTD][AD]{port}[/AD]");
        await sender.SendAsync(bytes, new IPEndPoint(IPAddress.Parse("224.0.2.60"), 4445));
    }
    var game = await seen.Task.WaitAsync(TimeSpan.FromSeconds(4));
    Check(game.Port == 30123, "local UDP multicast discovers Minecraft and rejects invalid ports");
    return;
}

if (args.Contains("--live"))
{
    await Exercise(Link.Endpoint(args[1]), Environment.GetEnvironmentVariable("Aurora__Password")!);
    return;
}

await LauncherTests.Worlds();
await LauncherTests.Packs(false);
try { Link.Endpoint("http://play.example.org"); throw new Exception("plaintext accepted"); }
catch (FormatException) { Check(true, "HTTPS required outside loopback"); }

var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
await using var app = builder.Build();
app.Urls.Add("http://127.0.0.1:0");
var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
var clock = new TestClock();
var room = new Room(secret, clock);
app.UseWebSockets();
room.Map(app);
await app.StartAsync();
try
{
    var url = new Uri(app.Urls.Single());
    await Exercise(url, secret);
    var stale = new AuroraConnection(url, "Alice", secret);
    await stale.RefreshAsync(0, default);
    clock.Now = clock.Now.AddSeconds(26);
    room.Expire();
    var next = new AuroraConnection(url, "Alice", secret);
    Check((await next.RefreshAsync(0, default)).Friends.Length == 0, "expired name available");
    await next.DisconnectAsync();
    await stale.DisconnectAsync();
}
finally { room.Stop(); await app.StopAsync(); }

static async Task Exercise(Uri url, string secret)
{
    using var timeout = new CancellationTokenSource(20000);
    var ct = timeout.Token;
    using var server = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    server.Start();
    var port = ((IPEndPoint)server.LocalEndpoint).Port;
    var echo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Reply(System.Net.Sockets.TcpClient socket)
    {
        using (socket)
        try
        {
            var stream = socket.GetStream();
            var handshake = new byte[20];
            await stream.ReadExactlyAsync(handshake, ct);
            if (handshake[19] == 1)
            {
                await stream.ReadExactlyAsync(new byte[2], ct);
                var json = System.Text.Encoding.UTF8.GetBytes("""{"version":{"name":"1.21.1"},"description":"Hello"}""");
                byte[] bytes = [(byte)(json.Length + 2), 0, (byte)json.Length, ..json];
                await stream.WriteAsync(bytes, ct);
                return;
            }
            if (handshake[19] != 2) throw new Exception("unexpected handshake");
            echo.TrySetResult();
            var data = new byte[12000];
            int len;
            while ((len = await stream.ReadAsync(data, ct)) > 0) await stream.WriteAsync(data.AsMemory(0, len), ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
    }
    var worker = Task.Run(async () =>
    {
        while (!ct.IsCancellationRequested)
            _ = Reply(await server.AcceptTcpClientAsync(ct));
    });
    var alice = new AuroraConnection(url, "Alice", secret);
    var bob = new AuroraConnection(url, "Bob", secret);
    try
    {
        var denied = new AuroraConnection(url, "Alice", secret + "x");
        await Reject(() => denied.RefreshAsync(0, ct), "пароль");
        Check(!(await alice.RefreshAsync(0, ct)).Hosting, "no sharing by default");
        await Reject(() => new AuroraConnection(url, "ALICE", secret).RefreshAsync(0, ct), "Ник занят");
        Check((await bob.RefreshAsync(0, ct)).Worlds.Length == 0, "private world omitted");
        Check((await alice.RefreshAsync(port, ct)).Hosting, "owner can publish a verified Minecraft world");
        var roster = await bob.RefreshAsync(0, ct);
        using (var anonymous = new System.Net.WebSockets.ClientWebSocket())
        {
            var uri = new UriBuilder(new Uri(url, "v2/play/" + roster.Friends.Single().World))
            {
                Scheme = url.Scheme == "https" ? "wss" : "ws", Port = url.Port
            };
            anonymous.Options.CollectHttpResponseDetails = true;
            try { await anonymous.ConnectAsync(uri.Uri, ct); }
            catch (System.Net.WebSockets.WebSocketException) { }
            Check(anonymous.HttpStatusCode == HttpStatusCode.Unauthorized, "anonymous guest rejected");
        }
        var world = roster.Worlds.Single();
        var endpoint = IPEndPoint.Parse(world.Address);
        Check(IPAddress.IsLoopback(endpoint.Address) && endpoint.Port != port, "guest socket is loopback-only");
        Check((await bob.RefreshAsync(0, ct)).Worlds.Single().Address == world.Address, "address stable across refresh");
        using var guest = new System.Net.Sockets.TcpClient();
        await guest.ConnectAsync(endpoint, ct);
        var game = guest.GetStream();
        byte[] handshake = [19,0,255,255,255,255,15,9,.. "127.0.0.1"u8.ToArray(),99,221,2];
        await game.WriteAsync(handshake.AsMemory(0, 3), ct);
        var data = RandomNumberGenerator.GetBytes(256 * 1024);
        byte[] payload = [..handshake[3..], ..data];
        var sending = game.WriteAsync(payload, ct).AsTask();
        while (!echo.Task.IsCompleted)
        {
            await alice.RefreshAsync(port, ct);
            await Task.Delay(150, ct);
        }
        await sending;
        var reply = new byte[data.Length];
        await game.ReadExactlyAsync(reply, ct);
        Check(data.SequenceEqual(reply), "256 KiB bidirectional via two WebSockets, split handshake, pipelined data");
        alice.StopSharing();
        await alice.RefreshAsync(0, ct);
        Check((await bob.RefreshAsync(0, ct)).Worlds.Length == 0, "unpublished world disappears");
        bool closed;
        try { closed = await game.ReadAsync(new byte[10], ct) == 0; }
        catch (IOException) { closed = true; }
        Check(closed, "unpublishing closes active game");
        await bob.DisconnectAsync();
        Check((await alice.RefreshAsync(0, ct)).Friends.Length == 0, "leave removes player");
    }
    finally
    {
        await timeout.CancelAsync();
        await alice.DisconnectAsync();
        await bob.DisconnectAsync();
        try { await worker; } catch (OperationCanceledException) { }
    }
}

sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}
