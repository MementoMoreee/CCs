namespace MineLauncher.Models;
public class LauncherSettings
{
    // Сохраняем поля прежних версий при перезаписи настроек.
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    public string CurseForgeApiKey { get; set; } = "";
    public int RamMb { get; set; } = 4096;
    public string LocalProfileName { get; set; } = "";
    /// <summary>Свой путь к java.exe / javaw.exe (необязательно).</summary>
    public string JavaPath { get; set; } = "";
    public int HostPort { get; set; } = 25565;
    public string LastVersion { get; set; } = "1.21.1";
    public string PackId { get; set; } = "";
    public string AuroraServer { get; set; } = "";
    public string AuroraName { get; set; } = "";
}
