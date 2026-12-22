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
    private bool _selected;
    [JsonIgnore] public bool IsSelected { get => _selected; set { if (_selected == value) return; _selected = value; Refresh(); } }
    [JsonIgnore] public Brush RowBorder => _selected ? Accent : Line;
    [JsonIgnore] public string Subtitle => $"{Tags}  ·  {MinecraftVersion}";

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    public ServerEntry Clone() => new()
    {
        Name = Name + " (копия)", Address = Address, MinecraftVersion = MinecraftVersion,
        FabricLoaderVersion = FabricLoaderVersion, Description = Description, Tags = Tags,
        CurseForgeModIds = CurseForgeModIds, UseFabric = UseFabric
    };

    private static SolidColorBrush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    private static readonly Brush Ok = B("#3DDC84"), Bad = B("#FF4D5E"), Muted = B("#C7A6AA"), Accent = B("#E50924"), Line = B("#4B111B");
    private static readonly Brush OkBg = B("#16301F"), BadBg = B("#3A0F16"), MutedBg = B("#2A1A1D");

    public override string ToString() => Name;
}
