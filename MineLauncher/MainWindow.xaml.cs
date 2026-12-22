using System.Collections.ObjectModel;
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
    private readonly ObservableCollection<ServerEntry> _view = new();
    private readonly ObservableCollection<LanGame> _lanGames = new();
    private readonly LauncherSettings _settings = JsonStore.LoadSettings();
    private readonly LocalServerService _host = new();
    private readonly LanDiscovery _discovery = new();
    private List<string> _versions = new() { "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.4", "1.19.2", "1.18.2", "1.16.5", "1.12.2" };
    private MSession? _session;
    private RadioButton? _prevNav;
    private bool _ready, _busy, _isAdmin;
    private ServerEntry? _selected;
    private RelayHostSession? _relayHost;
    private RelayJoinSession? _relayJoin;

    public MainWindow()
    {
        InitializeComponent();
        ServerItems.ItemsSource = _view;
        LanGamesList.ItemsSource = _lanGames;
        FilterStatusBox.ItemsSource = new[] { "Все статусы", "Онлайн", "Оффлайн" };
        FilterStatusBox.SelectedIndex = 0;
        NewTypeBox.ItemsSource = new[] { "Выживание", "Мини-игры", "Магия и технологии", "Креатив", "Моды", "Друзья (LAN)" };
        NewTypeBox.SelectedIndex = 0;
        FillVersionCombos();
        RebuildVersionFilter();
        HostPortBox.Text = _settings.HostPort.ToString();
        HostRamBox.Text = _settings.HostRamMb.ToString();
        HostMotdBox.Text = _settings.HostMotd;
        HostOfflineCheck.IsChecked = _settings.HostOfflineMode;
        RelayAddrBox.Text = _settings.RelayAddress;
        RelayRoomBox.Text = _settings.RelayRoom;
        RelayHostPortBox.Text = _settings.RelayHostPort.ToString();
        RelayJoinPortBox.Text = _settings.RelayJoinPort.ToString();
        NewsList.ItemsSource = NewsFeed.Items;
        _prevNav = NavHome;
        _ready = true;
        ApplyFilter();
        UpdateUserChip();

        StateChanged += (_, _) => RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        _host.Output += line => Dispatcher.InvokeAsync(() => AppendConsole(line));
        _host.Exited += code => Dispatcher.InvokeAsync(() => OnHostExited(code));
        _discovery.Found += g => Dispatcher.InvokeAsync(() => OnLanGame(g));

        var pingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        pingTimer.Tick += async (_, _) => await PingAllAsync();
        pingTimer.Start();
        var pruneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        pruneTimer.Tick += (_, _) => PruneLan();
        pruneTimer.Start();

        Loaded += async (_, _) =>
        {
            _discovery.Start();
            RefreshAdapters();
            await LoadVersionsAsync();
            await PingAllAsync();
        };
        Closing += (_, _) => { _discovery.Dispose(); _relayHost?.Dispose(); _relayJoin?.Dispose(); if (_host.IsRunning) _host.Stop(); };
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

    private void SaveServers() => JsonStore.SaveServers(_servers);

    // ───────── навигация ─────────
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton rb) return;
        var tag = rb.Tag as string ?? "home";
        if (tag == "admin")
        {
            (_prevNav ?? NavHome).IsChecked = true;
            if (EnsureAdminAccess()) OpenAdminPanel();
            return;
        }
        _prevNav = rb;
        ShowPage(tag);
    }

    private void ShowPage(string tag)
    {
        foreach (var p in new UIElement[] { HomePage, ServersPage, LanPage, ProfilePage, SettingsPage, LogsPage, ToolsPage }) p.Visibility = Visibility.Collapsed;
        switch (tag)
        {
            case "servers": ServersPage.Visibility = Visibility.Visible; break;
            case "lan": LanPage.Visibility = Visibility.Visible; RefreshAdapters(); break;
            case "profile":
                ProfilePage.Visibility = Visibility.Visible;
                ProfileNameBox.Text = Util.IsValidNick(_settings.LocalProfileName) ? _settings.LocalProfileName : (_session?.Username ?? "");
                SkinUrlBox.Text = _settings.SkinUrl; break;
            case "settings":
                SettingsPage.Visibility = Visibility.Visible;
                RamBox.Text = _settings.RamMb.ToString(); JavaBox.Text = _settings.JavaPath; ApiKeyBox.Text = _settings.CurseForgeApiKey; break;
            case "logs": LogsPage.Visibility = Visibility.Visible; RefreshLogs(); break;
            case "tools":
                ToolsPage.Visibility = Visibility.Visible;
                ToolsServerBox.ItemsSource = _servers.ToList();
                if (_servers.Count > 0) ToolsServerBox.SelectedIndex = 0; break;
            default: HomePage.Visibility = Visibility.Visible; break;
        }
    }

    private void GoProfile_Click(object s, RoutedEventArgs e) => NavProfile.IsChecked = true;
    private void GoLogs_Click(object s, RoutedEventArgs e) => NavLogs.IsChecked = true;
    private void GoSettings_Click(object s, RoutedEventArgs e) => NavSettings.IsChecked = true;
    private void LanTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        LanRelayPanel.Visibility = LanTabRelay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LanServerPanel.Visibility = LanTabServer.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LanNetPanel.Visibility = LanTabNet.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GoServers_Click(object s, RoutedEventArgs e) => NavServers.IsChecked = true;
    private void GoLan_Click(object s, RoutedEventArgs e) => NavLan.IsChecked = true;

    // ───────── админ ─────────
    private bool EnsureAdminAccess()
    {
        if (_isAdmin) return true;
        var access = new AdminAccessWindow { Owner = this };
        if (access.ShowDialog() != true) return false;
        _isAdmin = true;
        UpdateUserChip();
        UpdateStats();
        SetStatus("Выполнен вход администратора.");
        return true;
    }

    private void OpenAdminPanel()
    {
        new AdminPanelWindow(_servers) { Owner = this }.ShowDialog();
        RebuildVersionFilter();
        ApplyFilter();
    }

    private void ManageServers_Click(object s, RoutedEventArgs e) { if (EnsureAdminAccess()) OpenAdminPanel(); }

    private void UpdateUserChip()
    {
        var nick = _session?.Username ?? (Util.IsValidNick(_settings.LocalProfileName) ? _settings.LocalProfileName : null);
        UserNameText.Text = _isAdmin ? "admin" : (nick ?? "Гость");
        UserRoleText.Text = _isAdmin ? "Администратор" : "Игрок";
        WelcomeName.Text = nick ?? (_isAdmin ? "admin" : "игрок");
        ProfileStatus.Text = _session == null ? "Профиль не выбран — ник запросится при первом запуске." : $"Текущий профиль: {_session.Username}";
    }

    private void UpdateStats() { }

    // ───────── версии и фильтры ─────────
    private async Task LoadVersionsAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MineLauncher/2.0");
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
        var newSel = NewVersionBox.SelectedItem as string ?? "1.21.1";
        var hostSel = HostVersionBox.SelectedItem as string ?? _settings.HostVersion;
        var homeSel = HomeVersionBox.SelectedItem as string ?? _settings.LastVersion;
        HomeVersionBox.ItemsSource = _versions.ToList();
        SetCombo(HomeVersionBox, homeSel);
        NewVersionBox.ItemsSource = _versions.ToList();
        HostVersionBox.ItemsSource = _versions.ToList();
        SetCombo(NewVersionBox, newSel);
        SetCombo(HostVersionBox, hostSel);
    }

    private static void SetCombo(ComboBox box, string value)
    {
        var items = ((IEnumerable<string>)box.ItemsSource).ToList();
        if (!items.Contains(value)) { items.Insert(0, value); box.ItemsSource = items; }
        box.SelectedItem = value;
    }

    private void RebuildVersionFilter()
    {
        var old = FilterVersionBox.SelectedItem as string;
        var list = new List<string> { "Все версии" };
        list.AddRange(_servers.Select(s => s.MinecraftVersion).Distinct().OrderByDescending(v => v));
        FilterVersionBox.ItemsSource = list;
        FilterVersionBox.SelectedItem = old != null && list.Contains(old) ? old : "Все версии";
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (!_ready) return;
        var q = SearchBox.Text.Trim();
        var ver = FilterVersionBox.SelectedItem as string;
        var st = FilterStatusBox.SelectedIndex;
        _view.Clear();
        foreach (var s in _servers.Where(s =>
            (q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Address.Contains(q, StringComparison.OrdinalIgnoreCase) || s.MinecraftVersion.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(ver) || ver == "Все версии" || s.MinecraftVersion == ver) &&
            (st <= 0 || (st == 1 && s.Online == true) || (st == 2 && s.Online == false))))
            _view.Add(s);
        TotalText.Text = $"Всего серверов: {_servers.Count}";
        RefreshHomeCombo();
        UpdateStats();
    }

    // ───────── выбранный сервер (подсветка в списке) ─────────
    private void RefreshHomeCombo()
    {
        if (_selected == null || !_servers.Contains(_selected)) _selected = _servers.FirstOrDefault();
        foreach (var x in _servers) x.IsSelected = ReferenceEquals(x, _selected);
    }

    private void SelectServer(ServerEntry? s)
    {
        if (s == null) return;
        _selected = s;
        foreach (var x in _servers) x.IsSelected = ReferenceEquals(x, s);
    }

    private void RowSelect_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (RowServer(sender) is { } s) SelectServer(s);
    }

    private void HomeVersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || HomeVersionBox.SelectedItem is not string v) return;
        _settings.LastVersion = v; JsonStore.SaveSettings(_settings);
    }

    private async void HomePlay_Click(object sender, RoutedEventArgs e)
    {
        if (HomeVersionBox.SelectedItem is not string v) return;
        await PlayAsync(new ServerEntry { Name = "Minecraft " + v, MinecraftVersion = v, Address = "", Tags = "Одиночная игра" });
    }

    private void ServersScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        var sb = ((ScrollViewer)sender).ComputedVerticalScrollBarVisibility == Visibility.Visible ? SystemParameters.VerticalScrollBarWidth : 0;
        TableHeader.Margin = new Thickness(13, 0, 13 + sb, 6);
    }

    private async Task PingAllAsync()
    {
        await Task.WhenAll(_servers.ToList().Select(async s => { s.Online = await Util.IsOnlineAsync(s.Address); }));
        ApplyFilter();
    }

    // ───────── серверы ─────────
    private static ServerEntry? RowServer(object sender) => (sender as FrameworkElement)?.DataContext as ServerEntry;

    private void AddServerTop_Click(object s, RoutedEventArgs e)
    {
        if (!EnsureAdminAccess()) return;
        CreatePanel.Visibility = CreatePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (CreatePanel.Visibility == Visibility.Visible) NewNameBox.Focus();
    }

    private void RowEdit_Click(object sender, RoutedEventArgs e)
    {
        if (RowServer(sender) is not { } s || !EnsureAdminAccess()) return;
        if (new ServerEditorWindow(s) { Owner = this }.ShowDialog() != true) return;
        s.Refresh(); SaveServers(); RebuildVersionFilter(); ApplyFilter();
    }

    private void RowCopy_Click(object sender, RoutedEventArgs e)
    {
        if (RowServer(sender) is not { } s || !EnsureAdminAccess()) return;
        _servers.Add(s.Clone()); SaveServers(); RebuildVersionFilter(); ApplyFilter();
    }

    private void RowAddr_Click(object sender, RoutedEventArgs e)
    {
        if (RowServer(sender) is not { } s) return;
        try { Clipboard.SetText(s.Address); SetStatus("Адрес скопирован: " + s.Address); } catch { SetStatus("Не удалось обратиться к буферу обмена."); }
    }

    private async void RowPlay_Click(object sender, RoutedEventArgs e)
    {
        if (RowServer(sender) is { } s) await PlayAsync(s);
    }

    private void CreateServer_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminAccess()) return;
        var name = NewNameBox.Text.Trim();
        var addr = string.IsNullOrWhiteSpace(NewAddrBox.Text) ? "localhost:25565" : NewAddrBox.Text.Trim();
        if (name.Length == 0) { MessageBox.Show("Введите название сервера."); return; }
        try { Util.ParseAddress(addr); } catch (FormatException ex) { MessageBox.Show(ex.Message); return; }
        var item = new ServerEntry
        {
            Name = name, Address = addr,
            MinecraftVersion = NewVersionBox.SelectedItem as string ?? "1.21.1",
            Tags = NewTypeBox.SelectedItem as string ?? "Выживание",
            Description = ""
        };
        _servers.Add(item); SaveServers();
        NewNameBox.Clear();
        _selected = item;
        RebuildVersionFilter(); ApplyFilter();
        _ = Task.Run(async () => { var ok = await Util.IsOnlineAsync(item.Address); await Dispatcher.InvokeAsync(() => { item.Online = ok; ApplyFilter(); }); });
        SetStatus($"Сервер «{name}» создан.");
    }

    // ───────── профиль ─────────
    private void OfflineLogin_Click(object sender, RoutedEventArgs e)
    {
        var nick = ProfileNameBox.Text.Trim();
        var skin = SkinUrlBox.Text.Trim();
        if (!Util.IsValidNick(nick)) { MessageBox.Show("Ник: 3–16 символов, латинские буквы, цифры и «_».", "Неверный ник"); return; }
        if (skin.Length > 0 && (!Uri.TryCreate(skin, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        { MessageBox.Show("Ссылка на скин должна начинаться с http:// или https://."); return; }
        _session = MSession.CreateOfflineSession(nick);
        _settings.LocalProfileName = nick; _settings.SkinUrl = skin;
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
            _settings.LocalProfileName = nick;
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
        _settings.RamMb = ram; _settings.JavaPath = java; _settings.CurseForgeApiKey = ApiKeyBox.Text.Trim();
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
                        MessageBox.Show($"Minecraft завершился с кодом {code}.\n\nПоследние строки вывода:\n{tail}\n\nПолный журнал: {logPath}\n(Логи → в лаунчере)",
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

    // ───────── LAN ─────────
    private void RefreshAdapters_Click(object s, RoutedEventArgs e) => RefreshAdapters();

    private void RefreshAdapters()
    {
        AdaptersList.ItemsSource = NetworkInfo.GetAdapters();
        var radmin = NetworkInfo.FindRadmin();
        RadminButton.Content = radmin != null ? "Открыть Radmin VPN" : "Скачать Radmin VPN";
        RadminHint.Text = "Radmin VPN создаёт виртуальную сеть: все друзья входят в одну сеть и получают адреса вида 26.x.x.x. Отдай другу свой адрес из списка + порт сервера.";
    }

    private void Radmin_Click(object s, RoutedEventArgs e)
    {
        try
        {
            var path = NetworkInfo.FindRadmin();
            Process.Start(new ProcessStartInfo(path ?? "https://www.radmin-vpn.com/") { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    private void AppendConsole(string line)
    {
        if (ConsoleBox.Text.Length > 100000) ConsoleBox.Text = ConsoleBox.Text[^50000..];
        ConsoleBox.AppendText(line + "\n");
        ConsoleBox.ScrollToEnd();
    }

    private void OnHostExited(int code)
    {
        HostStartButton.Content = "▶  Запустить сервер";
        HostStartButton.IsEnabled = true;
        HostJoinText.Text = "";
        AppendConsole($"[Сервер остановлен, код {code}]");
    }

    private async void HostStart_Click(object sender, RoutedEventArgs e)
    {
        if (_host.IsRunning)
        {
            HostStartButton.IsEnabled = false;
            await Task.Run(() => _host.Stop());
            return;
        }
        var version = HostVersionBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(version)) { MessageBox.Show("Выбери версию."); return; }
        if (!int.TryParse(HostPortBox.Text, out var port) || port < 1024 || port > 65535) { MessageBox.Show("Порт: число от 1024 до 65535."); return; }
        if (!int.TryParse(HostRamBox.Text, out var ram) || ram < 1024 || ram > 32768) { MessageBox.Show("RAM сервера: от 1024 до 32768 МБ."); return; }
        if (MessageBox.Show("Для запуска сервера нужно принять Minecraft EULA (https://aka.ms/MinecraftEULA).\n\nПринимаешь условия?",
                "Minecraft EULA", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        _settings.HostVersion = version; _settings.HostPort = port; _settings.HostRamMb = ram;
        _settings.HostOfflineMode = HostOfflineCheck.IsChecked == true; _settings.HostMotd = HostMotdBox.Text.Trim();
        JsonStore.SaveSettings(_settings);

        HostStartButton.IsEnabled = false;
        try
        {
            var dir = Path.Combine(LocalServerService.HostRoot, Util.SafeName(version));
            var info = await _host.PrepareAsync(version, dir, new Progress<string>(AppendConsole));
            var java = _host.FindJava(info.JavaComponent, info.JavaMajor, _settings.JavaPath);
            if (java == null)
                throw new InvalidOperationException($"Не найдена Java {info.JavaMajor}. Запусти клиент Minecraft {version} хотя бы раз (Java скачается автоматически) " +
                    "или укажи путь к java.exe в Настройках.");
            AppendConsole($"[Java: {java}]");
            AppendConsole("[Если Windows спросит про доступ к сети — разреши для частных сетей]");
            _host.Start(java, dir, ram, port, _settings.HostOfflineMode, _settings.HostMotd);
            HostStartButton.Content = "■  Остановить сервер";
            var lines = NetworkInfo.GetAdapters().Select(a => $"{a.Kind}: {a.Address}:{port}");
            HostJoinText.Text = "Адреса для друзей:\n" + string.Join("\n", lines) + $"\nСебе: localhost:{port}";
        }
        catch (Exception ex)
        {
            AppendConsole("Ошибка: " + ex.Message);
            MessageBox.Show(ex.Message, "Сервер не запущен", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { HostStartButton.IsEnabled = true; }
    }

    // ───────── релей-комнаты ─────────
    private bool TryReadRelayInput(out string host, out int relayPort, out string room)
    {
        host = ""; relayPort = 0; room = RelayRoomBox.Text.Trim();
        try { (host, relayPort) = RelayProtocol.ParseAddress(RelayAddrBox.Text); }
        catch (FormatException ex) { MessageBox.Show(ex.Message); return false; }
        if (!RelayProtocol.IsValidRoom(room)) { MessageBox.Show(RelayProtocol.Explain("ERR bad-room")); return false; }
        _settings.RelayAddress = RelayAddrBox.Text.Trim(); _settings.RelayRoom = room;
        return true;
    }

    private static bool TryReadPort(TextBox box, string what, out int port)
    {
        if (int.TryParse(box.Text, out port) && port is >= 1024 and <= 65535) return true;
        MessageBox.Show($"{what}: число от 1024 до 65535."); return false;
    }

    private async void RelayHost_Click(object sender, RoutedEventArgs e)
    {
        if (_relayHost != null) { StopRelayHost("Комната закрыта."); return; }
        if (!TryReadRelayInput(out var host, out var relayPort, out var room) || !TryReadPort(RelayHostPortBox, "Порт Minecraft-сервера", out var localPort)) return;
        _settings.RelayHostPort = localPort; JsonStore.SaveSettings(_settings);
        RelayHostButton.IsEnabled = false;
        RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextMuted");
        RelayStatusText.Text = "Подключаюсь к релею…";
        try
        {
            var session = new RelayHostSession(host, relayPort, room, localPort);
            session.Log += m => Dispatcher.InvokeAsync(() => AppendConsole("[Релей] " + m));
            session.Closed += () => Dispatcher.InvokeAsync(() => { if (_relayHost == session) StopRelayHost("Связь с релеем потеряна — комната закрыта.", true); });
            await session.StartAsync();
            _relayHost = session;
            RelayHostButton.Content = "■  Закрыть комнату";
            RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("Green");
            RelayStatusText.Text = $"Комната «{room}» открыта (Minecraft-сервер на порту {localPort}). Друзьям: релей {RelayAddrBox.Text.Trim()}, комната «{room}» → «Подключиться».";
        }
        catch (Exception ex)
        {
            RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("AccentSoft");
            RelayStatusText.Text = "Не удалось открыть комнату: " + ex.Message;
        }
        finally { RelayHostButton.IsEnabled = true; }
    }

    private void StopRelayHost(string message, bool error = false)
    {
        _relayHost?.Dispose(); _relayHost = null;
        RelayHostButton.Content = "▶  Открыть комнату";
        RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource(error ? "AccentSoft" : "TextMuted");
        RelayStatusText.Text = message;
    }

    private async void RelayJoin_Click(object sender, RoutedEventArgs e)
    {
        if (_relayJoin != null)
        {
            _relayJoin.Dispose(); _relayJoin = null;
            RelayJoinButton.Content = "⇄  Подключиться";
            RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextMuted");
            RelayStatusText.Text = "Подключение к комнате остановлено.";
            return;
        }
        if (!TryReadRelayInput(out var host, out var relayPort, out var room) || !TryReadPort(RelayJoinPortBox, "Локальный порт", out var localPort)) return;
        _settings.RelayJoinPort = localPort; JsonStore.SaveSettings(_settings);
        RelayJoinButton.IsEnabled = false;
        try
        {
            var session = new RelayJoinSession(host, relayPort, room, localPort);
            session.Log += m => Dispatcher.InvokeAsync(() => { RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("AccentSoft"); RelayStatusText.Text = m; });
            await session.StartAsync();
            _relayJoin = session;
            RelayJoinButton.Content = "■  Отключиться";
            var addr = $"localhost:{localPort}";
            RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("Green");
            RelayStatusText.Text = $"Готово: в Minecraft заходи на {addr} (комната «{room}»).";
            if (!_servers.Any(x => x.Address == addr))
                AddViaEditor(new ServerEntry { Name = "Релей: " + room, Address = addr, MinecraftVersion = _settings.HostVersion, Tags = "Друзья (LAN)", Description = "Комната на релее" });
        }
        catch (Exception ex)
        {
            RelayStatusText.Foreground = (System.Windows.Media.Brush)FindResource("AccentSoft");
            RelayStatusText.Text = "Не удалось подключиться: " + ex.Message;
        }
        finally { RelayJoinButton.IsEnabled = true; }
    }

    private void OnLanGame(LanGame g)
    {
        var ex = _lanGames.FirstOrDefault(x => x.Address == g.Address);
        if (ex != null) { ex.LastSeen = DateTime.UtcNow; return; }
        _lanGames.Add(g);
        UpdateStats();
    }

    private void PruneLan()
    {
        var old = _lanGames.Where(g => (DateTime.UtcNow - g.LastSeen).TotalSeconds > 20).ToList();
        if (old.Count == 0) return;
        foreach (var g in old) _lanGames.Remove(g);
        UpdateStats();
    }

    private void AddViaEditor(ServerEntry entry)
    {
        if (new ServerEditorWindow(entry) { Owner = this }.ShowDialog() != true) return;
        _servers.Add(entry); SaveServers(); RebuildVersionFilter(); ApplyFilter();
        _ = PingAllAsync();
        SetStatus($"Добавлено: {entry.Name}");
    }

    private void LanAdd_Click(object s, RoutedEventArgs e)
    {
        if (LanGamesList.SelectedItem is not LanGame g) { MessageBox.Show("Выбери игру в списке."); return; }
        AddViaEditor(new ServerEntry { Name = g.Title, Address = g.Address, MinecraftVersion = _settings.HostVersion, Tags = "Друзья (LAN)", Description = "Игра по локальной сети" });
    }

    private void JoinIp_Click(object s, RoutedEventArgs e)
    {
        var addr = JoinIpBox.Text.Trim();
        try { Util.ParseAddress(addr); } catch (FormatException ex) { MessageBox.Show(ex.Message); return; }
        if (addr.Length == 0) return;
        AddViaEditor(new ServerEntry { Name = "LAN " + addr, Address = addr, MinecraftVersion = _settings.HostVersion, Tags = "Друзья (LAN)", Description = "Игра по локальной сети" });
        JoinIpBox.Clear();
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
        if (ToolsServerBox.SelectedItem is ServerEntry sv) OpenFolder(GameService.InstanceDir(sv)); else MessageBox.Show("Выбери сервер.");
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
        if (ToolsServerBox.SelectedItem is not ServerEntry sv) { MessageBox.Show("Выбери сервер."); return; }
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
