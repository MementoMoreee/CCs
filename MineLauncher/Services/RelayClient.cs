using System.Net;
using System.Net.Sockets;

namespace MineLauncher.Services;

/// <summary>Хост: держит управляющее соединение с релеем и пробрасывает игроков на локальный Minecraft-сервер.</summary>
public sealed class RelayHostSession : IDisposable
{
    public event Action<string>? Log;
    public event Action? Closed;

    private readonly string _relayHost, _room;
    private readonly int _relayPort, _localPort;
    private readonly CancellationTokenSource _cts = new();
    private TcpClient? _control;
    private bool _disposed;

    public RelayHostSession(string relayHost, int relayPort, string room, int localPort)
    { _relayHost = relayHost; _relayPort = relayPort; _room = room; _localPort = localPort; }

    public async Task StartAsync()
    {
        var c = new TcpClient();
        try
        {
            using var t = new CancellationTokenSource(8000);
            await c.ConnectAsync(_relayHost, _relayPort, t.Token);
            RelayProtocol.Tune(c);
            var s = c.GetStream();
            await RelayProtocol.WriteLineAsync(s, "HOST " + _room, t.Token);
            var reply = await RelayProtocol.ReadLineAsync(s, t.Token);
            if (reply != "OK") throw new InvalidOperationException(RelayProtocol.Explain(reply));
            _control = c;
            _ = Task.Run(() => LoopAsync(c, s));
        }
        catch (OperationCanceledException) { c.Dispose(); throw new TimeoutException("Релей не отвечает."); }
        catch { c.Dispose(); throw; }
    }

    private async Task LoopAsync(TcpClient c, NetworkStream s)
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await RelayProtocol.ReadLineAsync(s, _cts.Token);
                if (line == null) break;
                if (line.StartsWith("CONN ")) { var id = line[5..].Trim(); _ = Task.Run(() => BridgeAsync(id)); }
            }
        }
        catch { }
        finally
        {
            c.Dispose();
            if (!_disposed) { Log?.Invoke("Соединение с релеем потеряно."); Closed?.Invoke(); }
        }
    }

    private async Task BridgeAsync(string id)
    {
        using var relay = new TcpClient();
        using var local = new TcpClient();
        try
        {
            await relay.ConnectAsync(_relayHost, _relayPort, _cts.Token);
            RelayProtocol.Tune(relay);
            var rs = relay.GetStream();
            bool localOk = true;
            try { await local.ConnectAsync(IPAddress.Loopback, _localPort, _cts.Token); RelayProtocol.Tune(local); }
            catch (OperationCanceledException) { return; }
            catch { localOk = false; Log?.Invoke($"Minecraft-сервер на порту {_localPort} не отвечает."); }
            await RelayProtocol.WriteLineAsync(rs, $"DATA {_room} {id}", _cts.Token);
            if (!localOk) return; // закрытие обоих сокетов оборвёт игрока сразу
            Log?.Invoke("Игрок подключился.");
            await RelayProtocol.PipeAsync(rs, local.GetStream());
        }
        catch { }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _control?.Dispose(); } catch { }
    }
}

/// <summary>Игрок: слушает localhost:порт и пробрасывает каждое подключение Minecraft в комнату на релее.</summary>
public sealed class RelayJoinSession : IDisposable
{
    public event Action<string>? Log;

    private readonly string _relayHost, _room;
    private readonly int _relayPort, _localPort;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;

    public RelayJoinSession(string relayHost, int relayPort, string room, int localPort)
    { _relayHost = relayHost; _relayPort = relayPort; _room = room; _localPort = localPort; }

    public async Task StartAsync()
    {
        try
        {
            using var c = new TcpClient();
            using var t = new CancellationTokenSource(8000);
            await c.ConnectAsync(_relayHost, _relayPort, t.Token);
            var s = c.GetStream();
            await RelayProtocol.WriteLineAsync(s, "CHECK " + _room, t.Token);
            var reply = await RelayProtocol.ReadLineAsync(s, t.Token);
            if (reply != "OK") throw new InvalidOperationException(RelayProtocol.Explain(reply));
        }
        catch (OperationCanceledException) { throw new TimeoutException("Релей не отвечает."); }

        _listener = new TcpListener(IPAddress.Loopback, _localPort);
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(_cts.Token);
                RelayProtocol.Tune(client);
                _ = Task.Run(() => BridgeAsync(client));
            }
            catch { break; }
        }
    }

    private async Task BridgeAsync(TcpClient game)
    {
        using var _g = game;
        using var relay = new TcpClient();
        try
        {
            await relay.ConnectAsync(_relayHost, _relayPort, _cts.Token);
            RelayProtocol.Tune(relay);
            var rs = relay.GetStream();
            await RelayProtocol.WriteLineAsync(rs, "JOIN " + _room, _cts.Token);
            var reply = await RelayProtocol.ReadLineAsync(rs, _cts.Token);
            if (reply != "OK") { Log?.Invoke(RelayProtocol.Explain(reply)); return; }
            await RelayProtocol.PipeAsync(game.GetStream(), rs);
        }
        catch { }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
    }
}
