using System.Net;
using System.Text.RegularExpressions;

namespace Aurora;

public record Registration(string Name, string Password, string Session, string? World);
public record Departure(string Session);
public record Member(string Name, string? World)
{
    public string Label => World == null ? Name : $"{Name}   ·   Мир открыт";
}
public record Roster(Member[] Friends, string[] Invites);

public static class Link
{
    public static bool ValidId(string? value, int length) =>
        value?.Length == length && value.All(char.IsAsciiHexDigit);
    public static bool ValidName(string? name) =>
        name != null && Regex.IsMatch(name, @"\A[A-Za-z0-9_]{3,16}\z");
    public static Uri Endpoint(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var url) ||
            !(url.Scheme == "https" || (url.Scheme == "http" && IPAddress.TryParse(url.Host, out var ip) && IPAddress.IsLoopback(ip))) ||
            url.UserInfo != "" || url.Query != "" || url.Fragment != "" || url.AbsolutePath != "/")
            throw new FormatException("Укажи доверенный HTTPS-адрес сервера Aurora без пути.");
        return url;
    }
}
