using System.IO;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MineLauncher.Services;

public static class Util
{
    public static string SafeName(string value)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
        value = value.Trim();
        return string.IsNullOrWhiteSpace(value) ? "server" : value;
    }

    public static bool IsValidNick(string nick) => Regex.IsMatch(nick ?? "", @"^[A-Za-z0-9_]{3,16}$");

    public static (string host, int port) ParseAddress(string input)
    {
        var parts = input.Trim().Split(':', 2);
        if (parts.Length == 1) return (parts[0], 25565);
        if (!int.TryParse(parts[1], out var port) || port is < 1 or > 65535) throw new FormatException("Неверный порт сервера.");
        return (parts[0], port);
    }

    public static List<(int projectId, int fileId)> ParseModIds(string? text)
    {
        var result = new List<(int, int)>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var line in text.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], out var p) && int.TryParse(parts[1], out var f) && p > 0 && f > 0)
                result.Add((p, f));
            else throw new FormatException($"Неверная запись «{line}». Формат: ProjectID:FileID.");
        }
        return result.Distinct().ToList();
    }

    public static async Task<bool> IsOnlineAsync(string address, int timeoutMs = 1500)
    {
        try
        {
            var (host, port) = ParseAddress(address);
            using var cts = new CancellationTokenSource(timeoutMs);
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch { return false; }
    }

    public static string ReadShared(string path, int maxChars = 80000)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        var text = sr.ReadToEnd();
        return text.Length > maxChars ? "…\r\n" + text[^maxChars..] : text;
    }
}
