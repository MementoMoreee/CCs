using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Aurora;

// Only the owner advertises a world. No machine addresses or remote ports are accepted.
public sealed class Room(string password, TimeProvider clock)
{
    sealed class Player(string name)
    {
        public readonly string Name = name;
        public string? World;
        public DateTimeOffset Expires;
    }

    sealed class Join(Player owner, Player guest)
    {
        public readonly Player Host = owner;
        public readonly Player Guest = guest;
        public readonly CancellationTokenSource Stop = new();
        public readonly TaskCompletionSource<WebSocket> HostSocket = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Claimed;
    }

    readonly Dictionary<string, Player> players = new();
    readonly Dictionary<string, Join> games = new();
    readonly object gate = new();
    readonly byte[] passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
    bool stopping;

    public void Map(WebApplication app)
    {
        app.MapPost("/v2/room", (Registration request) => Heartbeat(request));
        app.MapPost("/v2/leave", (Departure request) => Leave(request));
        app.MapGet("/v2/play/{world}", (HttpContext ctx, string world) => Play(ctx, world));
        app.MapGet("/v2/accept/{ticket}", (HttpContext ctx, string ticket) => Accept(ctx, ticket));
    }

    public IResult Heartbeat(Registration req)
    {
        if (!Link.ValidName(req.Name) || !Link.ValidId(req.Session, 64) ||
            req.Password is not { Length: >= 16 and <= 128 } ||
            (req.World != null && !Link.ValidId(req.World, 32))) return Results.BadRequest();
        if (!CryptographicOperations.FixedTimeEquals(passwordHash, SHA256.HashData(Encoding.UTF8.GetBytes(req.Password))))
            return Results.Unauthorized();
        lock (gate)
        {
            ExpireLocked();
            if (stopping) return Results.StatusCode(503);
            players.TryGetValue(req.Session, out var player);
            if ((player != null && player.Name != req.Name) ||
                players.Values.Any(p => p != player && (p.Name.Equals(req.Name, StringComparison.OrdinalIgnoreCase)
                    || (req.World != null && p.World == req.World)))) return Results.Conflict();
            if (player == null)
            {
                if (players.Count >= 64) return Results.StatusCode(503);
                players.Add(req.Session, player = new Player(req.Name));
            }
            if (player.World != req.World)
            {
                foreach (var game in games.Values.Where(g => g.Host == player).ToArray()) game.Stop.Cancel();
                player.World = req.World;
            }
            player.Expires = clock.GetUtcNow().AddSeconds(25);
            return Results.Ok(new Roster(
                players.Values.Where(p => p != player).Select(p => new Member(p.Name, p.World)).ToArray(),
                games.Where(g => g.Value.Host == player && !g.Value.Claimed && !g.Value.Stop.IsCancellationRequested)
                    .Select(g => g.Key).ToArray()));
        }
    }

    public IResult Leave(Departure req)
    {
        if (!Link.ValidId(req.Session, 64)) return Results.BadRequest();
        lock (gate) Remove(req.Session);
        return Results.NoContent();
    }

    void Remove(string session)
    {
        if (!players.Remove(session, out var player)) return;
        foreach (var game in games.Values.Where(g => g.Host == player || g.Guest == player).ToArray()) game.Stop.Cancel();
    }

    void ExpireLocked()
    {
        var now = clock.GetUtcNow();
        foreach (var session in players.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray()) Remove(session);
    }

    public void Expire() { lock (gate) ExpireLocked(); }
    public void Stop()
    {
        lock (gate)
        {
            stopping = true;
            foreach (var game in games.Values.ToArray()) game.Stop.Cancel();
            players.Clear();
        }
    }

    Player? Authenticate(HttpContext ctx)
    {
        ExpireLocked();
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (!ctx.WebSockets.IsWebSocketRequest || !auth.StartsWith("Bearer ", StringComparison.Ordinal) ||
            !players.TryGetValue(auth[7..], out var player))
        {
            ctx.Response.StatusCode = 401;
            return null;
        }
        return player;
    }

    async Task Play(HttpContext ctx, string world)
    {
        Join game;
        var ticket = Guid.NewGuid().ToString("N");
        lock (gate)
        {
            var guest = Authenticate(ctx);
            if (guest == null) return;
            var host = players.Values.FirstOrDefault(p => p.World == world);
            if (host == null || host == guest) { ctx.Response.StatusCode = 404; return; }
            if (games.Count >= 48 || games.Values.Count(g => g.Guest == guest) >= 4)
            { ctx.Response.StatusCode = 429; return; }
            games.Add(ticket, game = new Join(host, guest));
        }
        try
        {
            using var guest = await ctx.WebSockets.AcceptWebSocketAsync();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, game.Stop.Token);
            var host = await game.HostSocket.Task.WaitAsync(TimeSpan.FromSeconds(12), linked.Token);
            var a = Forward(guest, host, linked.Token);
            var b = Forward(host, guest, linked.Token);
            await Task.WhenAny(a, b);
            linked.Cancel();
            await Task.WhenAll(a, b);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or TimeoutException or IOException) { }
        finally
        {
            lock (gate) games.Remove(ticket);
            game.Finished.TrySetResult();
            game.Stop.Dispose();
        }
    }

    async Task Accept(HttpContext ctx, string ticket)
    {
        Join game;
        lock (gate)
        {
            var player = Authenticate(ctx);
            if (player == null) return;
            if (!games.TryGetValue(ticket, out var pending) || pending.Host != player ||
                pending.Claimed || pending.Stop.IsCancellationRequested) { ctx.Response.StatusCode = 404; return; }
            game = pending;
            game.Claimed = true;
        }
        try
        {
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
            game.HostSocket.TrySetResult(socket);
            await game.Finished.Task.WaitAsync(ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException) { }
        finally
        {
            lock (gate)
                if (games.ContainsKey(ticket)) game.Stop.Cancel();
        }
    }

    static async Task Forward(WebSocket from, WebSocket to, CancellationToken ct)
    {
        Memory<byte> buffer = new byte[16384];
        while (true)
        {
            var frame = await from.ReceiveAsync(buffer, ct);
            if (frame.MessageType != WebSocketMessageType.Binary) return;
            if (frame.Count != 0) await to.SendAsync(buffer[..frame.Count], WebSocketMessageType.Binary, true, ct);
        }
    }
}
