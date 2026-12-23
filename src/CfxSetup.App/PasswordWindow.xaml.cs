using System.Windows;

namespace CfxSetup.App
{
    public partial class PasswordWindow : Window
    {
        public PasswordWindow(string title, string message, string ok, string cancel)
        {
            InitializeComponent();
            Title = title;
            Message.Text = message;
            Ok.Content = ok;
            Cancel.Content = cancel;
            Loaded += (_, _) => Box.Focus();
        }

        public string Password => Box.Password;

        private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
