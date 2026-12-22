namespace MineLauncher.Models;
public class LauncherSettings
{
    public string PlayerNameHint { get; set; } = "";
    public string CurseForgeApiKey { get; set; } = "";
    public int RamMb { get; set; } = 4096;
    public string LocalProfileName { get; set; } = "";
    public string SkinUrl { get; set; } = "";
    /// <summary>Свой путь к java.exe / javaw.exe (необязательно).</summary>
    public string JavaPath { get; set; } = "";
    // LAN-сервер
    public string HostVersion { get; set; } = "1.21.1";
    public int HostPort { get; set; } = 25565;
    public int HostRamMb { get; set; } = 2048;
    public bool HostOfflineMode { get; set; } = true;
    public string HostMotd { get; set; } = "MineLauncher LAN";
    public string LastVersion { get; set; } = "1.21.1";
    // Релей-комнаты
    public string RelayAddress { get; set; } = "localhost:25600";
    public string RelayRoom { get; set; } = "";
    public int RelayHostPort { get; set; } = 25565;
    public int RelayJoinPort { get; set; } = 25570;
}
