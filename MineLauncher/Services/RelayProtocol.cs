using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace MineLauncher.Services;

/// <summary>
/// Протокол релея (общий для лаунчера и консольного сервера Relay).
/// Первая строка соединения — команда (ASCII, завершается \n):
///   HOST room        — хост открывает управляющее соединение; ответ OK / ERR code
///   JOIN room        — игрок просит соединение; ответ OK, дальше сырой поток
///   DATA room id     — хост отвечает на «CONN id» новым соединением, дальше сырой поток
///   CHECK room       — проверка существования комнаты: OK / ERR no-room
/// Релей → хосту по управляющему соединению: «CONN id» (новый игрок) и «PING».
/// </summary>
public static class RelayProtocol
{
    public const int DefaultPort = 25600;
    private static readonly Regex RoomRx = new(@"^[A-Za-z0-9_\-]{3,32}$");

    public static bool IsValidRoom(string? room) => room != null && RoomRx.IsMatch(room);

    public static (string host, int port) ParseAddress(string input)
    {
        var parts = (input ?? "").Trim().Split(':', 2);
        if (parts[0].Length == 0) throw new FormatException("Укажи адрес релея, например 203.0.113.5:25600.");
        if (parts.Length == 1) return (parts[0], DefaultPort);
        if (!int.TryParse(parts[1], out var port) || port is < 1 or > 65535) throw new FormatException("Неверный порт релея.");
        return (parts[0], port);
    }

    public static void Tune(TcpClient c)
    {
        try { c.NoDelay = true; c.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); } catch { }
    }

    /// <summary>Читает строку побайтно (без буфера), чтобы не «съесть» начало потока данных.</summary>
    public static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct = default)
    {
        var buf = new byte[1];
        var sb = new StringBuilder();
        while (true)
        {
            var n = await s.ReadAsync(buf.AsMemory(0, 1), ct);
            if (n == 0) return sb.Length == 0 ? null : sb.ToString();
            if (buf[0] == (byte)'\n') return sb.ToString().TrimEnd('\r');
            if (sb.Length >= 256) throw new IOException("Слишком длинная строка протокола.");
            sb.Append((char)buf[0]);
        }
    }

    public static async Task WriteLineAsync(Stream s, string line, CancellationToken ct = default)
    {
        var b = Encoding.UTF8.GetBytes(line + "\n");
        await s.WriteAsync(b, ct);
        await s.FlushAsync(ct);
    }

    /// <summary>Перекачивает данные в обе стороны, пока одна из сторон не закроется. Потоки закрывает вызывающий.</summary>
    public static async Task PipeAsync(Stream a, Stream b, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var t1 = CopyAsync(a, b, cts.Token);
        var t2 = CopyAsync(b, a, cts.Token);
        await Task.WhenAny(t1, t2);
        cts.Cancel();
        await Task.WhenAll(t1, t2);
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken ct)
    {
        try { await from.CopyToAsync(to, 81920, ct); } catch { }
    }

    public static string Explain(string? reply) => reply switch
    {
        null => "Релей закрыл соединение.",
        "ERR room-exists" => "Комната с таким названием уже занята.",
        "ERR no-room" => "Такой комнаты нет — хост ещё не открыл её.",
        "ERR timeout" => "Хост не ответил вовремя (проверь, что Minecraft-сервер запущен).",
        "ERR bad-room" => "Название комнаты: 3–32 символа, латиница, цифры, «-» и «_».",
        _ => "Ответ релея: " + reply
    };
}
