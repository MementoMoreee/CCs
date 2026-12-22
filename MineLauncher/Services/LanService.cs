using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;

namespace MineLauncher.Services;

public sealed record NetAdapterInfo(string Name, string Address, string Kind)
{
    public string Display => $"{Address}   ·   {Kind}";
}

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
    public static List<NetAdapterInfo> GetAdapters()
    {
        var list = new List<NetAdapterInfo>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.")) continue;
                    list.Add(new NetAdapterInfo(nic.Name, ip, Classify(nic.Description + " " + nic.Name, ip)));
                }
            }
        }
        catch { }
        return list.OrderBy(a => a.Kind == "Radmin VPN" ? 0 : a.Kind == "Локальная сеть" ? 1 : 2).ToList();
    }

    private static string Classify(string text, string ip)
    {
        if (text.Contains("Radmin", StringComparison.OrdinalIgnoreCase) || ip.StartsWith("26.")) return "Radmin VPN";
        if (text.Contains("Hamachi", StringComparison.OrdinalIgnoreCase) || ip.StartsWith("25.")) return "Hamachi";
        if (text.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)) return "ZeroTier";
        if (text.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) || ip.StartsWith("100.")) return "Tailscale";
        if (ip.StartsWith("192.168.") || ip.StartsWith("10.") || Regex.IsMatch(ip, @"^172\.(1[6-9]|2\d|3[01])\.")) return "Локальная сеть";
        return "Сеть";
    }

    public static string? FindRadmin()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Radmin VPN", "RadminVPN.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Radmin VPN", "RadminVPN.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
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
            foreach (var a in NetworkInfo.GetAdapters())
            {
                try { _udp.JoinMulticastGroup(group, IPAddress.Parse(a.Address)); } catch { }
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
                if (!m.Success || !int.TryParse(m.Groups[2].Value, out var port)) continue;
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
