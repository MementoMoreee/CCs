using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Aurora;

namespace MineLauncher.Services;

public record LinkState(Member[] Friends, FriendWorld[] Worlds, bool Hosting, long Milliseconds);

public sealed class AuroraConnection(Uri endpoint, string name, string password)
{
    static readonly HttpClient Api = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(7), MaxResponseContentBufferSize = 65536
    };
    static readonly HttpMessageInvoker Transport = new(new SocketsHttpHandler { AllowAutoRedirect = false });
    readonly string session = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<string, TcpListener> listeners = new();
    readonly ConcurrentDictionary<string, byte> handling = new();
    readonly SemaphoreSlim slots = new(32);
    CancellationTokenSource? sharing;
    int hostingPort, shareRevision;
    string? world;
    bool registered;

    public void StopSharing()
    {
        shareRevision++;
        sharing?.Cancel();
        sharing?.Dispose();
        sharing = null;
        hostingPort = 0;
        world = null;
    }

    // Only the local player chooses the port. Never open a socket to a destination sent by a peer.
    public async Task<LinkState> RefreshAsync(int localPort, CancellationToken ct)
    {
        if (hostingPort != localPort) StopSharing();
        var revision = shareRevision;
        if (localPort != 0 && await FriendWorlds.LocalGameAsync(localPort, ct) && revision == shareRevision)
        {
            if (world == null)
            {
                sharing = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                hostingPort = localPort;
                world = Guid.NewGuid().ToString("N");
            }
        }
        else StopSharing();

        var advertised = world;
        var started = System.Diagnostics.Stopwatch.StartNew();
        using var response = await Api.PostAsJsonAsync(new Uri(endpoint, "v2/room"),
            new Registration(name, password, session, advertised), ct);
        started.Stop();
        if (!response.IsSuccessStatusCode)
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new InvalidOperationException("Неверный пароль группы."),
                HttpStatusCode.Conflict => new InvalidOperationException("Ник занят. Выбери другой или подожди 25 секунд."),
                HttpStatusCode.NotFound => new InvalidOperationException("Обнови сервер Aurora на VPS до версии 2.5."),
                _ => new HttpRequestException($"Сервер Aurora недоступен ({(int)response.StatusCode}).")
            };
        registered = true;
        var roster = await response.Content.ReadFromJsonAsync<Roster>(ct);
        if (roster?.Friends == null || roster.Invites == null || roster.Friends.Length > 63 ||
            roster.Friends.Any(m => m == null || !Link.ValidName(m.Name) || (m.World != null && !Link.ValidId(m.World, 32))) ||
            roster.Invites.Length > 48 || roster.Invites.Any(x => !Link.ValidId(x, 32)))
            throw new InvalidDataException("Сервер вернул неверный список участников.");
        ct.ThrowIfCancellationRequested();

        if (advertised == world && sharing != null)
        {
            var port = hostingPort;
            var shareToken = sharing.Token;
            foreach (var ticket in roster.Invites)
                if (handling.TryAdd(ticket, 0))
                    _ = Task.Run(() => HostAsync(ticket, port, shareToken));
        }

        var open = roster.Friends.Where(m => m.World != null).ToArray();
        foreach (var key in listeners.Keys.Except(open.Select(m => m.World!)).ToArray())
        {
            listeners[key].Stop();
            listeners.Remove(key);
        }
        var entries = new List<FriendWorld>();
        foreach (var member in open)
        {
            var id = member.World!;
            if (!listeners.TryGetValue(id, out var listener))
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start(8);
                listeners.Add(id, listener);
                _ = Task.Run(() => ListenAsync(listener, id, lifetime.Token));
            }
            entries.Add(new FriendWorld($"Мир {member.Name}", listener.LocalEndpoint.ToString()!, "Aurora Link"));
        }
        return new LinkState(roster.Friends, entries.ToArray(), world != null, started.ElapsedMilliseconds);
    }

    async Task ListenAsync(TcpListener listener, string id, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var game = await listener.AcceptTcpClientAsync(ct);
                if (!slots.Wait(0)) { game.Dispose(); continue; }
                _ = PlayAsync(game, id, ct);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
    }

    async Task<ClientWebSocket> ConnectAsync(string route, CancellationToken ct)
    {
        var url = new UriBuilder(new Uri(endpoint, route))
        {
            Scheme = endpoint.Scheme == "https" ? "wss" : "ws", Port = endpoint.Port
        };
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", "Bearer " + session);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await ws.ConnectAsync(url.Uri, Transport, timeout.Token);
            return ws;
        }
        catch { ws.Dispose(); throw; }
    }

    async Task PlayAsync(TcpClient game, string id, CancellationToken ct)
    {
        using (game)
        try
        {
            game.NoDelay = true;
            using var ws = await ConnectAsync("v2/play/" + id, ct);
            await BridgeAsync(game.GetStream(), ws, ct);
        }
        catch (Exception ex) when (Closed(ex)) { }
        finally { slots.Release(); }
    }

    async Task HostAsync(string ticket, int port, CancellationToken ct)
    {
        try
        {
            using var ws = await ConnectAsync("v2/accept/" + ticket, ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(7));
            var handshake = await ReadHandshakeAsync(ws, timeout.Token);
            if (!await FriendWorlds.LocalGameAsync(port, timeout.Token)) return;
            using var game = new TcpClient { NoDelay = true };
            await game.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            var stream = game.GetStream();
            await stream.WriteAsync(handshake, timeout.Token);
            await BridgeAsync(stream, ws, ct);
        }
        catch (Exception ex) when (Closed(ex)) { }
        finally { handling.TryRemove(ticket, out _); }
    }

    static bool Closed(Exception ex) => ex is SocketException or IOException or WebSocketException
        or OperationCanceledException or ObjectDisposedException or InvalidDataException or HttpRequestException;

    // Require a Java handshake before opening the host's game socket. Preserve any pipelined bytes.
    static async Task<ReadOnlyMemory<byte>> ReadHandshakeAsync(WebSocket ws, CancellationToken ct)
    {
        var bytes = new byte[2048];
        int pos = 0, end = 0;
        async Task Fill(int required)
        {
            if (required > bytes.Length) throw new InvalidDataException();
            while (end < required)
            {
                var chunk = await ws.ReceiveAsync(bytes.AsMemory(end), ct);
                if (chunk.MessageType != WebSocketMessageType.Binary) throw new InvalidDataException();
                end += chunk.Count;
            }
        }
        async Task<uint> VarInt()
        {
            uint result = 0;
            for (var shift = 0; shift < 35; shift += 7)
            {
                await Fill(pos + 1);
                var b = bytes[pos++];
                if (shift == 28 && b > 15) throw new InvalidDataException();
                result |= (uint)(b & 127) << shift;
                if (b < 128) return result;
            }
            throw new InvalidDataException();
        }
        var length = await VarInt();
        if (length is < 6 or > 1500) throw new InvalidDataException();
        var last = pos + (int)length;
        await Fill(last);
        if (await VarInt() != 0) throw new InvalidDataException();
        _ = await VarInt(); // protocol version
        var addressLength = await VarInt();
        if (addressLength is 0 or > 1020 || pos + addressLength + 3 != last || bytes[last - 1] is not (1 or 2 or 3))
            throw new InvalidDataException();
        return bytes.AsMemory(0, end);
    }

    static async Task BridgeAsync(NetworkStream game, WebSocket ws, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Send()
        {
            Memory<byte> data = new byte[16384];
            int n;
            while ((n = await game.ReadAsync(data, stop.Token)) > 0)
                await ws.SendAsync(data[..n], WebSocketMessageType.Binary, true, stop.Token);
        }
        async Task Receive()
        {
            Memory<byte> data = new byte[16384];
            while (true)
            {
                var chunk = await ws.ReceiveAsync(data, stop.Token);
                if (chunk.MessageType != WebSocketMessageType.Binary) return;
                await game.WriteAsync(data[..chunk.Count], stop.Token);
            }
        }
        var up = Send();
        var down = Receive();
        await Task.WhenAny(up, down);
        stop.Cancel();
        await Task.WhenAll(up, down);
    }

    public async Task DisconnectAsync()
    {
        lifetime.Cancel();
        StopSharing();
        foreach (var listener in listeners.Values) listener.Stop();
        listeners.Clear();
        if (!registered) return;
        using var timeout = new CancellationTokenSource(3000);
        using var response = await Api.PostAsJsonAsync(new Uri(endpoint, "v2/leave"), new Departure(session), timeout.Token);
        response.EnsureSuccessStatusCode();
    }
}
