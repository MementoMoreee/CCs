using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using MineLauncher.Services;

namespace MineLauncherRelay;

public sealed class RelayHub
{
    private sealed class Room
    {
        public required string Name { get; init; }
        public required TcpClient Control { get; init; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public ConcurrentDictionary<string, TaskCompletionSource<TcpClient>> Pending { get; } = new();
    }

    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private int _sessions;

    private static void Log(string text) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");

    public async Task RunAsync(int port, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Log($"Релей запущен, порт {port}. Ctrl+C — остановить.");
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            RelayProtocol.Tune(client);
            _ = Task.Run(() => HandleAsync(client, ct));
        }
    }

    private async Task HandleAsync(TcpClient c, CancellationToken ct)
    {
        var handoff = false;
        try
        {
            var s = c.GetStream();
            string? line;
            using (var head = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                head.CancelAfter(TimeSpan.FromSeconds(10));
                line = await RelayProtocol.ReadLineAsync(s, head.Token);
            }
            var p = (line ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) return;
            var cmd = p[0].ToUpperInvariant();
            if (!RelayProtocol.IsValidRoom(p[1])) { await RelayProtocol.WriteLineAsync(s, "ERR bad-room", ct); return; }
            var name = p[1];
            switch (cmd)
            {
                case "HOST": await HostAsync(c, s, name, ct); break;
                case "JOIN": await JoinAsync(s, name, ct); break;
                case "CHECK": await RelayProtocol.WriteLineAsync(s, _rooms.ContainsKey(name) ? "OK" : "ERR no-room", ct); break;
                case "DATA":
                    if (p.Length >= 3 && _rooms.TryGetValue(name, out var room) && room.Pending.TryGetValue(p[2], out var tcs) && tcs.TrySetResult(c))
                        handoff = true; // сокетом дальше владеет обработчик JOIN
                    break;
            }
        }
        catch { }
        finally { if (!handoff) c.Dispose(); }
    }

    private async Task HostAsync(TcpClient c, NetworkStream s, string name, CancellationToken ct)
    {
        var room = new Room { Name = name, Control = c };
        if (!_rooms.TryAdd(name, room)) { await RelayProtocol.WriteLineAsync(s, "ERR room-exists", ct); return; }
        Log($"Комната «{name}» открыта.");
        using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await RelayProtocol.WriteLineAsync(s, "OK", ct);
            _ = PingLoopAsync(room, pingCts.Token);
            while (await RelayProtocol.ReadLineAsync(s, ct) != null) { }
        }
        catch { }
        finally
        {
            pingCts.Cancel();
            ((ICollection<KeyValuePair<string, Room>>)_rooms).Remove(new(name, room));
            foreach (var t in room.Pending.Values) t.TrySetCanceled();
            Log($"Комната «{name}» закрыта.");
        }
    }

    private static async Task PingLoopAsync(Room room, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
                await SendControlAsync(room, "PING", ct);
            }
        }
        catch { }
    }

    private static async Task SendControlAsync(Room room, string text, CancellationToken ct)
    {
        await room.WriteLock.WaitAsync(ct);
        try { await RelayProtocol.WriteLineAsync(room.Control.GetStream(), text, ct); }
        finally { room.WriteLock.Release(); }
    }

    private async Task JoinAsync(NetworkStream s, string name, CancellationToken ct)
    {
        if (!_rooms.TryGetValue(name, out var room)) { await RelayProtocol.WriteLineAsync(s, "ERR no-room", ct); return; }
        var id = Guid.NewGuid().ToString("N")[..12];
        var tcs = new TaskCompletionSource<TcpClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        room.Pending[id] = tcs;
        try
        {
            await SendControlAsync(room, "CONN " + id, ct);
            if (await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(10), ct)) != tcs.Task || tcs.Task.IsCanceled)
            { await RelayProtocol.WriteLineAsync(s, "ERR timeout", ct); return; }
            using var hostSide = tcs.Task.Result;
            await RelayProtocol.WriteLineAsync(s, "OK", ct);
            var n = Interlocked.Increment(ref _sessions);
            Log($"Игрок → «{name}» (сессий: {n})");
            try { await RelayProtocol.PipeAsync(s, hostSide.GetStream(), ct); }
            finally { Interlocked.Decrement(ref _sessions); }
        }
        finally { room.Pending.TryRemove(id, out _); }
    }
}
