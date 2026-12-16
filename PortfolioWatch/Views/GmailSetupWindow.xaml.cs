using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Navigation;

namespace PortfolioWatch.Views
{
    public enum GmailSetupResult { Cancel, Saved, Disconnected }

    public partial class GmailSetupWindow : Window
    {
        public GmailSetupResult Result { get; private set; } = GmailSetupResult.Cancel;
        public string Email => EmailBox.Text.Trim();
        public string Password => PasswordBox.Password;

        /// <summary>Returns null when the connection works, otherwise an error message.</summary>
        public Func<string, string, Task<string?>>? Tester { get; set; }

        public GmailSetupWindow(string currentEmail, bool isConnected)
        {
            InitializeComponent();
            EmailBox.Text = currentEmail;
            DisconnectButton.Visibility = isConnected ? Visibility.Visible : Visibility.Collapsed;
            if (isConnected)
            {
                StatusText.Text = "Connected. Enter a new App Password to replace the stored one, or Disconnect to remove it.";
            }
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(Email) || !Email.Contains('@'))
            {
                StatusText.Text = "Enter the Gmail address that receives your Fidelity emails.";
                return;
            }
            if (Password.Replace(" ", string.Empty).Length < 8)
            {
                StatusText.Text = "Paste the 16-character App Password from Google.";
                return;
            }

            SaveButton.IsEnabled = false;
            StatusText.Text = "Connecting to Gmail...";
            try
            {
                string? error = Tester != null ? await Tester(Email, Password) : null;
                if (error == null)
                {
                    Result = GmailSetupResult.Saved;
                    DialogResult = true;
                    Close();
                    return;
                }
                StatusText.Text = error;
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Connection test failed: {ex.Message}";
            }
            finally
            {
                SaveButton.IsEnabled = true;
            }
        }

        private void Disconnect_Click(object sender, RoutedEventArgs e)
        {
            Result = GmailSetupResult.Disconnected;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Result = GmailSetupResult.Cancel;
            DialogResult = false;
            Close();
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
            e.Handled = true;
        }
    }
}
