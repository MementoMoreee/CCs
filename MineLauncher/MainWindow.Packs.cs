using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MineLauncher.Models;
using MineLauncher.Services;

namespace MineLauncher;

public partial class MainWindow
{
    record PackRow(Pack Pack, bool Installed)
    {
        public string Action => Installed ? "Выбрать" : "Скачать";
    }

    static readonly HttpClient PackHttp = new() { Timeout = TimeSpan.FromMinutes(2) };
    readonly PackStore packs = new(Path.Combine(JsonStore.Root, "instances"), PackHttp);
    Pack[] installed = [];
    CancellationTokenSource? download;

    Pack? SelectedPack => ActivePack.SelectedIndex > 0 && ActivePack.SelectedIndex <= installed.Length
        ? installed[ActivePack.SelectedIndex - 1] : null;

    void LoadPacks(string? selected = null)
    {
        installed = packs.Installed().OrderBy(x => x.Label).ToArray();
        PackItems.ItemsSource = installed.Select(p => new PackRow(p, true))
            .Concat(PackStore.Catalog.Where(p => !installed.Any(i => i.Id == p.Id)).Select(p => new PackRow(p, false))).ToList();
        ActivePack.ItemsSource = installed.Select(p => p.Label).Prepend("Без модов").ToList();
        ActivePack.SelectedIndex = 1 + Array.FindIndex(installed, p => p.Id == selected);
    }

    static ServerEntry PackEntry(Pack pack) => new()
    {
        Name = pack.Folder, Address = "", MinecraftVersion = pack.Minecraft,
        FabricLoaderVersion = pack.Loader, UseFabric = true
    };

    ServerEntry CurrentGame() => SelectedPack is { } p ? PackEntry(p) : SinglePlayer(_settings.LastVersion);

    void Pack_Changed(object sender, SelectionChangedEventArgs e)
    {
        HomeVersionBox.Visibility = SelectedPack == null ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(ActivePack, SelectedPack == null ? 1 : 2);
        if (!_ready || ActivePack.SelectedIndex < 0) return;
        _settings.PackId = SelectedPack?.Id ?? "";
        JsonStore.SaveSettings(_settings);
    }

    void BrowsePacks_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://modrinth.com/modpacks?g=categories:fabric") { UseShellExecute = true }); }
        catch (Exception ex) { PackStatus.Text = ex.Message; }
    }

    async void ImportPack_Click(object sender, RoutedEventArgs e)
    {
        if (download != null) { download.Cancel(); return; }
        var picker = new OpenFileDialog { Filter = "Modrinth (*.mrpack)|*.mrpack" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            using var zip = ZipFile.OpenRead(picker.FileName);
            var pack = PackStore.ReadPack(zip);
            if (MessageBox.Show(this, $"Установить «{pack.Label}»? Моды выполняют код на ПК. Используй только доверенные сборки.",
                "Импорт", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await DownloadAsync(pack, zip);
        }
        catch (Exception ex) { PackStatus.Text = "Не удалось открыть сборку. " + ex.Message; }
    }

    async void PackAction_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PackRow row) return;
        if (!row.Installed) { await DownloadAsync(row.Pack, null); return; }
        ActivePack.SelectedIndex = Array.IndexOf(installed, row.Pack) + 1;
        NavPlay.IsChecked = true;
    }

    async Task DownloadAsync(Pack pack, ZipArchive? zip)
    {
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMinutes(30));
        download = cts;
        PackItems.IsEnabled = false;
        ImportPackButton.Content = "Отменить";
        try
        {
            var progress = new Progress<string>(message => { if (download == cts) PackStatus.Text = message; });
            await packs.InstallAsync(pack, zip, progress, cts.Token);
            LoadPacks(pack.Id);
            PackStatus.Text = $"Сборка «{pack.Title}» установлена и выбрана в разделе «Играть».";
        }
        catch (OperationCanceledException) { PackStatus.Text = "Загрузка отменена или истекло время ожидания."; }
        catch (Exception ex) { PackStatus.Text = "Установка не завершена. " + ex.Message; }
        finally
        {
            download = null;
            PackItems.IsEnabled = true;
            ImportPackButton.Content = "Импорт .mrpack";
        }
    }
}
