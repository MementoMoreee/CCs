using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace MineLauncher.Services;

public sealed class LanGame
{
    public string Motd { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public string Address => $"{Host}:{Port}";
    public string Title => string.IsNullOrWhiteSpace(Motd) ? "Мир в локальной сети" : Motd;
}

public static class NetworkInfo
{
    public static HashSet<string> LocalAddresses()
    {
        var addresses = new HashSet<string> { "127.0.0.1" };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) addresses.Add(a.Address.ToString());
        }
        return addresses;
    }
}

/// <summary>Слушает UDP-рассылку Minecraft «Открыть для сети» (224.0.2.60:4445).</summary>
public sealed class LanDiscovery : IDisposable
{
    public event Action<LanGame>? Found;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;

    public void Start()
    {
        if (_udp != null) return;
        try
        {
            _udp = new UdpClient(AddressFamily.InterNetwork);
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, 4445));
            var group = IPAddress.Parse("224.0.2.60");
            foreach (var a in NetworkInfo.LocalAddresses())
            {
                try { _udp.JoinMulticastGroup(group, IPAddress.Parse(a)); } catch { }
            }
            _cts = new CancellationTokenSource();
            _ = LoopAsync(_udp, _cts.Token);
        }
        catch { Dispose(); }
    }

    private async Task LoopAsync(UdpClient udp, CancellationToken ct)
    {
        var rx = new Regex(@"\[MOTD\](.*?)\[/MOTD\]\[AD\](\d+)\[/AD\]", RegexOptions.Singleline);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var res = await udp.ReceiveAsync(ct);
                var m = rx.Match(Encoding.UTF8.GetString(res.Buffer));
                if (!m.Success || !int.TryParse(m.Groups[2].Value, out var port) || port is < 1 or > 65535) continue;
                Found?.Invoke(new LanGame { Motd = m.Groups[1].Value, Host = res.RemoteEndPoint.Address.ToString(), Port = port });
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { await Task.Delay(500, CancellationToken.None); }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Close(); } catch { }
        _udp = null; _cts = null;
    }
}
