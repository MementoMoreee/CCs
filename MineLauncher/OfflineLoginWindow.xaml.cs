using System.Windows;
namespace MineLauncher;
public partial class OfflineLoginWindow : Window
{
    public string PlayerName => NameBox.Text;
    public OfflineLoginWindow() => InitializeComponent();
    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (!Services.Util.IsValidNick(name))
        {
            MessageBox.Show("Ник должен содержать 3–16 символов: латинские буквы, цифры и подчёркивание.");
            return;
        }
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
