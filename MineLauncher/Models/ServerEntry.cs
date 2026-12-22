using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace MineLauncher.Models;

public class ServerEntry : INotifyPropertyChanged
{
    public string Name { get; set; } = "Мой сервер";
    public string Address { get; set; } = "localhost:25565";
    public string MinecraftVersion { get; set; } = "1.21.1";
    public string FabricLoaderVersion { get; set; } = "";
    public string Description { get; set; } = "Описание сервера";
    public string Tags { get; set; } = "Выживание";
    public string? CurseForgeModIds { get; set; } = "";
    /// <summary>Ставить Fabric. Если есть моды — Fabric включается автоматически.</summary>
    public bool UseFabric { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool? _online;

    [JsonIgnore] public bool? Online
    {
        get => _online;
        set { _online = value; Refresh(); }
    }
    [JsonIgnore] public string StatusText => _online switch { true => "● Онлайн", false => "● Оффлайн", _ => "● …" };
    [JsonIgnore] public Brush StatusBrush => _online switch { true => Ok, false => Bad, _ => Muted };
    [JsonIgnore] public Brush StatusBg => _online switch { true => OkBg, false => BadBg, _ => MutedBg };
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private static SolidColorBrush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    private static readonly Brush Ok = B("#50E9B3"), Bad = B("#FF4D5E"), Muted = B("#AEC6DD");
    private static readonly Brush OkBg = B("#103A39"), BadBg = B("#422030"), MutedBg = B("#13243C");

    public override string ToString() => Name;
}
