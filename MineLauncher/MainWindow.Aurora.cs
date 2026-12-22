using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using Aurora;
using MineLauncher.Services;

namespace MineLauncher;

public partial class MainWindow
{
    CancellationTokenSource? linkStop;
    Task? linkTask;
    AuroraConnection? activeLink;
    bool closingLink;

    async void OnAuroraClosing(object? sender, CancelEventArgs e)
    {
        if (linkTask == null || linkTask.IsCompleted) return;
        e.Cancel = true;
        if (closingLink) return;
        closingLink = true;
        linkStop?.Cancel();
        await linkTask;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }

    private void AuroraToggle_Click(object sender, RoutedEventArgs e)
    {
        if (linkStop != null)
        {
            AuroraToggle.IsEnabled = false;
            linkStop.Cancel();
            return;
        }
        try
        {
            var uri = Link.Endpoint(AuroraUrl.Text);
            var nick = AuroraName.Text.Trim();
            if (!Link.ValidName(nick)) throw new FormatException("Ник содержит от 3 до 16 латинских букв, цифр или знаков _.");
            if (AuroraPassword.Password.Length < 16) throw new FormatException("Пароль группы должен содержать минимум 16 символов.");
            _settings.AuroraName = nick;
            _settings.AuroraServer = uri.AbsoluteUri;
            JsonStore.SaveSettings(_settings);
            activeLink = new AuroraConnection(uri, nick, AuroraPassword.Password);
            AuroraPassword.Clear();
            linkStop = new CancellationTokenSource();
            linkTask = RunLinkAsync(activeLink, linkStop.Token);
        }
        catch (Exception ex) { AuroraStatus.Text = ex.Message; }
    }

    private void ShareWorld_Click(object sender, RoutedEventArgs e)
    {
        if (ShareWorld.IsChecked == true)
        {
            if (!TryReadPort(AuroraPort, "Порт Minecraft", out var port))
            {
                ShareWorld.IsChecked = false;
                return;
            }
            _settings.HostPort = port;
            AuroraStatus.Text = "Проверяем, открыт ли мир Minecraft…";
        }
        else
        {
            activeLink?.StopSharing();
            AuroraStatus.Text = "Доступ к миру закрыт.";
        }
        AuroraPort.IsEnabled = ShareWorld.IsChecked != true;
    }

    private void ShowLink(LinkState? state)
    {
        AuroraMembers.ItemsSource = state?.Friends;
        online = state?.Worlds ?? [];
        ShowWorlds();
    }

    private async Task RunLinkAsync(AuroraConnection connection, CancellationToken ct)
    {
        AuroraCredentials.IsEnabled = false;
        AuroraToggle.Content = "Отключиться";
        AuroraStatus.Text = "Подключение к группе…";
        string result = "Вы отключились от группы.";
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    bool publish = ShareWorld.IsChecked == true;
                    var state = await connection.RefreshAsync(publish ? _settings.HostPort : 0, ct);
                    ShowLink(state);
                    ShareWorld.IsEnabled = true;
                    string status = state.Hosting ? "Мир открыт для группы" :
                        publish ? "Мир не отвечает. Проверь порт в чате Minecraft" : "В группе";
                    AuroraStatus.Text = $"{status}  ·  Друзей онлайн — {state.Friends.Length}  ·  Сервер — {state.Milliseconds} мс";
                    await Task.Delay(2000, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested &&
                    ex is HttpRequestException or TaskCanceledException or IOException)
                {
                    ShowLink(null);
                    AuroraStatus.Text = $"Повтор через 5 секунд. {ex.Message}";
                    await Task.Delay(5000, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { result = ex.Message; }
        finally
        {
            AuroraStatus.Text = "Отключение…";
            AuroraToggle.IsEnabled = false;
            try { await connection.DisconnectAsync(); }
            catch (Exception) { result += " Сервер удалит запись через 25 секунд."; }
            activeLink = null;
            ShareWorld.IsChecked = false;
            ShareWorld.IsEnabled = false;
            AuroraPort.IsEnabled = true;
            ShowLink(null);
            AuroraStatus.Text = result;
            AuroraCredentials.IsEnabled = AuroraToggle.IsEnabled = true;
            AuroraToggle.Content = "Подключиться";
            linkStop?.Dispose();
            linkStop = null;
        }
    }
}
