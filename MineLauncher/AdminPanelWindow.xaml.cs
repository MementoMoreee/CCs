using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using MineLauncher.Models;
using MineLauncher.Services;

namespace MineLauncher;
public partial class AdminPanelWindow : Window
{
    private readonly List<ServerEntry> _servers;
    private readonly ObservableCollection<ServerEntry> _visible = new();
    public AdminPanelWindow(List<ServerEntry> servers)
    {
        InitializeComponent();
        _servers = servers;
        ServerList.ItemsSource = _visible;
        RefreshList();
    }
    private void RefreshList()
    {
        var selected = ServerList.SelectedItem as ServerEntry;
        var query = SearchBox?.Text?.Trim() ?? "";
        _visible.Clear();
        foreach (var server in _servers.Where(s => string.IsNullOrWhiteSpace(query) || s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || s.Address.Contains(query, StringComparison.OrdinalIgnoreCase) || s.MinecraftVersion.Contains(query, StringComparison.OrdinalIgnoreCase))) _visible.Add(server);
        CountText.Text = $"Всего серверов: {_servers.Count}";
        if (selected != null) ServerList.SelectedItem = selected;
    }
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) { if (IsInitialized) RefreshList(); }
    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var server = new ServerEntry { Name = "Новый сервер", Address = "localhost:25565", MinecraftVersion = "1.21.1", Description = "Описание сервера", Tags = "Выживание" };
        var dialog = new ServerEditorWindow(server) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _servers.Add(server); JsonStore.SaveServers(_servers); RefreshList(); ServerList.SelectedItem = server;
    }
    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ServerList.SelectedItem is not ServerEntry server) { MessageBox.Show("Выберите сервер."); return; }
        if (new ServerEditorWindow(server) { Owner = this }.ShowDialog() != true) return;
        JsonStore.SaveServers(_servers); RefreshList(); ServerList.SelectedItem = server;
    }
    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ServerList.SelectedItem is not ServerEntry server) { MessageBox.Show("Выберите сервер."); return; }
        if (MessageBox.Show($"Удалить сервер «{server.Name}»?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _servers.Remove(server); JsonStore.SaveServers(_servers); RefreshList();
    }
    private void ServerList_SelectionChanged(object sender, SelectionChangedEventArgs e) { }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
