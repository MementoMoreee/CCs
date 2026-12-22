using System.Windows;
using MineLauncher.Services;

namespace MineLauncher;
public partial class AdminAccessWindow : Window
{
    public AdminAccessWindow()
    {
        InitializeComponent();
        if (!AdminSecurity.IsConfigured)
        {
            Heading.Text = "Создание администратора";
            Description.Text = "Первый запуск: придумайте пароль длиной не менее 10 символов. Сохраните его — восстановление не предусмотрено.";
            ConfirmBox.Visibility = Visibility.Visible;
            SubmitButton.Content = "Создать администратора";
        }
    }

    private void Submit_Click(object sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Password;
        if (!AdminSecurity.IsConfigured)
        {
            if (password.Length < 10) { ErrorText.Text = "Пароль должен содержать минимум 10 символов."; return; }
            if (password != ConfirmBox.Password) { ErrorText.Text = "Пароли не совпадают."; return; }
            if (!AdminSecurity.Setup(password)) { ErrorText.Text = "Не удалось создать учётную запись администратора."; return; }
        }
        else if (!AdminSecurity.Verify(password))
        {
            ErrorText.Text = "Неверный пароль администратора.";
            PasswordBox.Clear();
            return;
        }
        DialogResult = true;
    }
}
