using System.Windows;

using MineLauncher.Services;

namespace MineLauncher;

public partial class MainWindow
{
    readonly FriendWorlds worlds = new();
    HashSet<string> localAddresses = NetworkInfo.LocalAddresses();
    FriendWorld[] online = [];

    void UpdateLocalAddresses() => localAddresses = NetworkInfo.LocalAddresses();

    void OnLanGame(LanGame game)
    {
        if (localAddresses.Contains(game.Host))
        {
            if (ShareWorld.IsChecked != true && !AuroraPort.IsKeyboardFocusWithin && game.Port >= 1024) AuroraPort.Text = game.Port.ToString();
            return;
        }
        worlds.Observe(game);
        ShowWorlds();
    }

    void ShowWorlds()
    {
        var entries = worlds.List(online, DateTime.UtcNow);
        if (WorldItems.ItemsSource is not FriendWorld[] previous || !previous.SequenceEqual(entries))
            WorldItems.ItemsSource = entries;
        NoWorlds.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        WorldHint.Text = activeLink == null
            ? "Подключись в разделе «С друзьями» или откройте мир в одной локальной сети."
            : "Попроси друга открыть мир для сети и включить «Поделиться миром» в лаунчере.";
    }

    void CopyWorld_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FriendWorld world) return;
        try
        {
            Clipboard.SetText(world.Address);
            SetStatus("Адрес скопирован. Вставь его в Minecraft → Сетевая игра → Прямое подключение.");
        }
        catch (System.Runtime.InteropServices.COMException) { SetStatus("Не удалось скопировать адрес."); }
    }

    void RefreshWorlds_Click(object sender, RoutedEventArgs e)
    {
        UpdateLocalAddresses();
        _discovery.Dispose();
        _discovery.Start();
        ShowWorlds();
    }

    async void WorldPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FriendWorld world) return;
        var game = CurrentGame();
        game.Address = world.Address;
        await PlayAsync(game);
    }
}
