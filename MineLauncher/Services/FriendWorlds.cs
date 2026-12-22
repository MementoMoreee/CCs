using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;


namespace MineLauncher.Services;

public record FriendWorld(string Name, string Address, string Source);

// LAN announcements and Aurora registrations can describe the same world.
public sealed class FriendWorlds
{
    readonly Dictionary<string, LanGame> announced = new();
    public void Observe(LanGame game) => announced[game.Address] = game;
    public FriendWorld[] List(IEnumerable<FriendWorld> online, DateTime now)
    {
        foreach (var g in announced.Values.Where(g => now - g.LastSeen > TimeSpan.FromSeconds(15)).ToArray())
            announced.Remove(g.Address);
        return online.Concat(announced.Values.Select(g => new FriendWorld(g.Title, g.Address, "LAN")))
            .DistinctBy(w => w.Address).OrderBy(w => w.Name).ToArray();
    }

    public static async Task<bool> LocalGameAsync(int port, CancellationToken ct)
    {
        if (port is < 1024 or > 65535) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(2000);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            return await MinecraftStatusAsync(client.GetStream(), "127.0.0.1", port, timeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or System.IO.IOException or JsonException or OperationCanceledException)
        { return false; }
    }

    // Minecraft Java server list ping. A listening TCP socket alone is not a world.
    public static async Task<bool> MinecraftStatusAsync(System.IO.Stream stream, string ip, int port, CancellationToken ct)
    {
        byte[] host = Encoding.ASCII.GetBytes(ip);
        byte[] request = [(byte)(host.Length + 10), 0, 0xff, 0xff, 0xff, 0xff, 0x0f, (byte)host.Length,
            ..host, (byte)(port >> 8), (byte)port, 1, 1, 0];
        await stream.WriteAsync(request, ct);
        var one = new byte[1];
        async Task<(int Value, int Bytes)> ReadLength()
        {
            int value = 0;
            for (int i = 0; i < 3; i++)
            {
                await stream.ReadExactlyAsync(one, ct);
                value |= (one[0] & 127) << (7 * i);
                if (one[0] < 128) return (value, i + 1);
            }
            return (-1, 3);
        }
        var (length, _) = await ReadLength();
        if (length is < 4 or > 131072) return false;
        await stream.ReadExactlyAsync(one, ct);
        if (one[0] != 0) return false;
        var (size, bytes) = await ReadLength();
        if (size <= 0 || size + bytes + 1 != length) return false;
        var body = new byte[size];
        await stream.ReadExactlyAsync(body, ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("version", out _) &&
            root.TryGetProperty("description", out _);
    }
}
