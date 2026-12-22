using System.Windows;
namespace MineLauncher;
public partial class OfflineLoginWindow : Window
{
    public string PlayerName => NameBox.Text;
    public OfflineLoginWindow() => InitializeComponent();
    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9_]{3,16}$"))
        {
            MessageBox.Show("Ник должен содержать 3–16 символов: латинские буквы, цифры и подчёркивание.");
            return;
        }
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
