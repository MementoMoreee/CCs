using System.Windows;
namespace MineLauncher;
public partial class ApiKeyWindow : Window
{
    public string ApiKey => KeyBox.Text;
    public ApiKeyWindow() => InitializeComponent();
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(KeyBox.Text)) { MessageBox.Show("Вставь API key."); return; }
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
