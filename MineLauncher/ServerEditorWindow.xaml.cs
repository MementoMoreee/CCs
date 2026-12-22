using System.Windows;
using MineLauncher.Models;

namespace MineLauncher;
public partial class ServerEditorWindow : Window
{
    private readonly ServerEntry _server;
    public ServerEditorWindow(ServerEntry server)
    {
        InitializeComponent();
        _server = server;
        NameBox.Text = server.Name;
        AddressBox.Text = server.Address;
        VersionBox.Text = server.MinecraftVersion;
        FabricBox.Text = server.FabricLoaderVersion;
        DescriptionBox.Text = server.Description;
        TagsBox.Text = server.Tags;
        FabricCheck.IsChecked = server.UseFabric;
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text) || string.IsNullOrWhiteSpace(AddressBox.Text) || string.IsNullOrWhiteSpace(VersionBox.Text))
        {
            MessageBox.Show("Название, адрес и версия обязательны.");
            return;
        }
        _server.Name = NameBox.Text.Trim();
        _server.Address = AddressBox.Text.Trim();
        _server.MinecraftVersion = VersionBox.Text.Trim();
        _server.FabricLoaderVersion = FabricBox.Text.Trim();
        _server.Description = DescriptionBox.Text.Trim();
        _server.Tags = TagsBox.Text.Trim();
        _server.UseFabric = FabricCheck.IsChecked == true;
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
