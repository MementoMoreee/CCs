using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using MineLauncher.Models;
using MineLauncher.Services;

namespace MineLauncher;

public partial class MainWindow : Window
{
    private readonly List<ServerEntry> _servers = JsonStore.LoadServers();
    private readonly LauncherSettings _settings = JsonStore.LoadSettings();
    private readonly LanDiscovery _discovery = new();
    private List<string> _versions = new() { "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.4", "1.19.2", "1.18.2", "1.16.5", "1.12.2" };
    private MSession? _session;
    private bool _ready, _busy;

    public MainWindow()
    {
        InitializeComponent();
        FillVersionCombos();
        LoadPacks(_settings.PackId);
        AuroraUrl.Text = string.IsNullOrWhiteSpace(_settings.AuroraServer) ? "https://91.84.98.15:18443" : _settings.AuroraServer;
        AuroraName.Text = string.IsNullOrEmpty(_settings.AuroraName) ? _settings.LocalProfileName : _settings.AuroraName;
        AuroraPort.Text = _settings.HostPort.ToString();
        ProfileNameBox.Text = _settings.LocalProfileName;
        RamBox.Text = _settings.RamMb.ToString();
        JavaBox.Text = _settings.JavaPath;
        ApiKeyBox.Password = _settings.CurseForgeApiKey;
        _ready = true;
        ShowWorlds();
        UpdateUserChip();

        StateChanged += (_, _) => RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        _discovery.Found += game => Dispatcher.InvokeAsync(() => OnLanGame(game));
        var prune = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        prune.Tick += (_, _) => ShowWorlds();
        prune.Start();
        Loaded += async (_, _) => { _discovery.Start(); await LoadVersionsAsync(); };
        Closing += OnAuroraClosing;
        Closed += (_, _) => { download?.Cancel(); prune.Stop(); _discovery.Dispose(); };
    }

    // ───────── окно ─────────
    private void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object s, RoutedEventArgs e) => Close();

    private void SetStatus(string message, double? progress = null)
    {
        StatusText.Text = message;
        if (progress.HasValue) Progress.Value = Math.Clamp(progress.Value, 0, 100);
    }


    // ───────── навигация ─────────
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton rb) return;
        PlayPage.Visibility = rb.Tag is "play" ? Visibility.Visible : Visibility.Collapsed;
        LanPage.Visibility = rb.Tag is "lan" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = rb.Tag is "settings" ? Visibility.Visible : Visibility.Collapsed;
        PacksPage.Visibility = rb.Tag is "packs" ? Visibility.Visible : Visibility.Collapsed;
        if (rb.Tag is "settings") ShowSettingsTab();
    }

    private void GoProfile_Click(object s, RoutedEventArgs e)
    {
        TabProfile.IsChecked = true;
        NavSettings.IsChecked = true;
    }

    private void SettingsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_ready) ShowSettingsTab();
    }

    private void ShowSettingsTab()
    {
        GamePage.Visibility = TabGame.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ProfilePage.Visibility = TabProfile.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = TabLogs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ToolsPage.Visibility = TabTools.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabLogs.IsChecked == true) RefreshLogs();
        if (TabTools.IsChecked == true)
        {
            var selected = ToolsServerBox.SelectedItem as ServerEntry;
            var items = _servers.Prepend(SinglePlayer(_settings.LastVersion)).ToList();
            items.AddRange(installed.Select(p => PackEntry(p)));
            ToolsServerBox.ItemsSource = items;
            ToolsServerBox.SelectedItem = selected != null && items.Contains(selected) ? selected : items[0];
        }
    }

    private void UpdateUserChip()
    {
        var nick = _session?.Username ?? (Util.IsValidNick(_settings.LocalProfileName) ? _settings.LocalProfileName : null);
        UserNameText.Content = nick ?? "Войти";
        ProfileStatus.Text = nick == null ? "Профиль не выбран" : $"Текущий игрок — {nick}";
    }

    // ───────── версии ─────────
    private async Task LoadVersionsAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraPlay/2.5");
            var json = await http.GetStringAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");
            using var doc = JsonDocument.Parse(json);
            var list = doc.RootElement.GetProperty("versions").EnumerateArray()
                .Where(v => v.GetProperty("type").GetString() == "release")
                .Select(v => v.GetProperty("id").GetString()).Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().ToList();
            if (list.Count > 0) { _versions = list; FillVersionCombos(); }
        }
        catch { SetStatus("Список версий Mojang недоступен — используется встроенный."); }
    }

    private void FillVersionCombos()
    {
        var homeSel = HomeVersionBox.SelectedItem as string ?? _settings.LastVersion;
        HomeVersionBox.ItemsSource = _versions.ToList();
        SetCombo(HomeVersionBox, homeSel);
    }

    private static void SetCombo(ComboBox box, string value)
    {
        var items = ((IEnumerable<string>)box.ItemsSource).ToList();
        if (!items.Contains(value)) { items.Insert(0, value); box.ItemsSource = items; }
        box.SelectedItem = value;
    }

    private void HomeVersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || HomeVersionBox.SelectedItem is not string v) return;
        _settings.LastVersion = v; JsonStore.SaveSettings(_settings);
    }

    private static ServerEntry SinglePlayer(string version) =>
        new() { Name = "Minecraft " + version, MinecraftVersion = version, Address = "", Tags = "Одиночная игра" };

    private async void HomePlay_Click(object sender, RoutedEventArgs e)
    {
        await PlayAsync(CurrentGame());
    }

    // ───────── профиль ─────────
    private void OfflineLogin_Click(object sender, RoutedEventArgs e)
    {
        var nick = ProfileNameBox.Text.Trim();
        if (!Util.IsValidNick(nick)) { MessageBox.Show("Ник: 3–16 символов, латинские буквы, цифры и «_».", "Неверный ник"); return; }
        _session = MSession.CreateOfflineSession(nick);
        _settings.LocalProfileName = nick;
        JsonStore.SaveSettings(_settings);
        UpdateUserChip();
        SetStatus($"Оффлайн-профиль «{nick}» выбран.");
    }

    private async void MsLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            SetStatus("Открывается вход Microsoft…");
            var handler = JELoginHandlerBuilder.BuildDefault();
            _session = await handler.Authenticate();
            UpdateUserChip();
            SetStatus($"Вход выполнен: {_session.Username}");
        }
        catch (Exception ex) { SetStatus("Не удалось выполнить вход: " + ex.Message); }
        finally { _busy = false; }
    }

    private bool EnsureSession()
    {
        if (_session != null) return true;
        var nick = _settings.LocalProfileName.Trim();
        if (!Util.IsValidNick(nick))
        {
            var dlg = new OfflineLoginWindow { Owner = this };
            if (dlg.ShowDialog() != true) return false;
            nick = dlg.PlayerName.Trim();
            ProfileNameBox.Text = _settings.LocalProfileName = nick;
            JsonStore.SaveSettings(_settings);
        }
        _session = MSession.CreateOfflineSession(nick);
        UpdateUserChip();
        return true;
    }

    // ───────── настройки ─────────
    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RamBox.Text, out var ram) || ram < 2048 || ram > 32768) { MessageBox.Show("RAM: число от 2048 до 32768 МБ."); return; }
        var java = JavaBox.Text.Trim();
        if (java.Length > 0 && !File.Exists(java)) { MessageBox.Show("Файл Java не найден по указанному пути."); return; }
        _settings.RamMb = ram; _settings.JavaPath = java; _settings.CurseForgeApiKey = ApiKeyBox.Password.Trim();
        JsonStore.SaveSettings(_settings);
        SetStatus("Настройки сохранены.");
    }

    // ───────── запуск игры ─────────
    private async Task PlayAsync(ServerEntry server)
    {
        if (_busy) return;
        if (!EnsureSession()) return;
        _busy = true;
        try
        {
            var progress = new Progress<(string Text, double? Percent)>(p => SetStatus(p.Text, p.Percent));
            var result = await GameService.LaunchAsync(server, _session!, _settings, progress, (code, logPath, tail) =>
                Dispatcher.InvokeAsync(() =>
                {
                    SetStatus($"Minecraft завершился (код {code}). Журнал: {logPath}");
                    if (code != 0)
                        MessageBox.Show($"Minecraft завершился с кодом {code}.\n\nПоследние строки вывода:\n{tail}\n\nПолный журнал: {logPath}\n(Настройки → Журналы)",
                            "Игра закрылась с ошибкой", MessageBoxButton.OK, MessageBoxImage.Warning);
                }));
            SetStatus($"Minecraft запущен. Журнал: {result.LogPath}", 100);
        }
        catch (Exception ex)
        {
            SetStatus("Ошибка: " + ex.Message);
            MessageBox.Show(ex.ToString(), "Не удалось запустить Minecraft", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }

    private static bool TryReadPort(TextBox box, string what, out int port)
    {
        if (int.TryParse(box.Text, out port) && port is >= 1024 and <= 65535) return true;
        MessageBox.Show($"{what}: число от 1024 до 65535."); return false;
    }

    // ───────── логи ─────────
    private void RefreshLogs_Click(object s, RoutedEventArgs e) => RefreshLogs();

    private void RefreshLogs()
    {
        try
        {
            Directory.CreateDirectory(GameService.LogDir);
            var files = new DirectoryInfo(GameService.LogDir).GetFiles("launch-*.txt").OrderByDescending(f => f.LastWriteTime).Select(f => f.Name).ToList();
            LogFilesList.ItemsSource = files;
            if (files.Count > 0) LogFilesList.SelectedIndex = 0; else LogText.Text = "Журналов пока нет — запусти игру.";
        }
        catch (Exception ex) { LogText.Text = ex.Message; }
    }

    private void LogFilesList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (LogFilesList.SelectedItem is not string name) return;
        try { LogText.Text = Util.ReadShared(Path.Combine(GameService.LogDir, name)); LogText.ScrollToEnd(); }
        catch (Exception ex) { LogText.Text = ex.Message; }
    }

    private void OpenLogs_Click(object s, RoutedEventArgs e) => OpenFolder(GameService.LogDir);

    // ───────── инструменты ─────────
    private static void OpenFolder(string dir)
    {
        try { Directory.CreateDirectory(dir); Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    private void OpenLauncherDir_Click(object s, RoutedEventArgs e) => OpenFolder(JsonStore.Root);

    private void OpenInstanceDir_Click(object s, RoutedEventArgs e)
    {
        if (ToolsServerBox.SelectedItem is ServerEntry sv) OpenFolder(GameService.InstanceDir(sv)); else MessageBox.Show("Выбери сборку.");
    }

    private void CheckJava_Click(object s, RoutedEventArgs e)
    {
        var found = new List<string>();
        var instances = Path.Combine(JsonStore.Root, "instances");
        if (Directory.Exists(instances))
            foreach (var inst in Directory.GetDirectories(instances))
            {
                var rt = Path.Combine(inst, "runtime");
                if (Directory.Exists(rt)) found.AddRange(Directory.GetDirectories(rt).Select(d => $"{Path.GetFileName(inst)}: {Path.GetFileName(d)}"));
            }
        var custom = string.IsNullOrWhiteSpace(_settings.JavaPath) ? "не задан" : _settings.JavaPath;
        MessageBox.Show($"Свой путь к Java: {custom}\n\nУстановленные среды Java (скачиваются автоматически при первом запуске):\n" +
            (found.Count > 0 ? string.Join("\n", found) : "пока нет — запусти игру один раз"), "Java");
    }

    private void Reinstall_Click(object s, RoutedEventArgs e)
    {
        if (ToolsServerBox.SelectedItem is not ServerEntry sv) { MessageBox.Show("Выбери сборку."); return; }
        if (MessageBox.Show($"Удалить versions, libraries и runtime для «{sv.Name}»?\nМиры и моды останутся.", "Переустановка", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            var dir = GameService.InstanceDir(sv);
            foreach (var sub in new[] { "versions", "libraries", "runtime" })
            {
                var p = Path.Combine(dir, sub);
                if (Directory.Exists(p)) Directory.Delete(p, true);
            }
            SetStatus("Клиент очищен. При следующем запуске он скачается заново.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Не удалось очистить"); }
    }
}
