using System.IO;
using System.Text.Json;
using MineLauncher.Models;

namespace MineLauncher.Services;
public static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MineLauncher");
    private static string ServersPath => Path.Combine(Root, "servers.json");
    private static string SettingsPath => Path.Combine(Root, "settings.json");

    public static List<ServerEntry> LoadServers()
    {
        Directory.CreateDirectory(Root);
        if (!File.Exists(ServersPath)) return new();
        try { return JsonSerializer.Deserialize<List<ServerEntry>>(File.ReadAllText(ServersPath)) ?? new(); }
        catch { return new(); }
    }
    public static LauncherSettings LoadSettings()
    {
        Directory.CreateDirectory(Root);
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(SettingsPath)) ?? new() : new(); }
        catch { return new(); }
    }
    public static void SaveSettings(LauncherSettings settings)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, Options));
    }
}
