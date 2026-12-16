using System.Windows;

namespace PortfolioWatch.Views
{
    public enum FidelityLoginResult { Cancel, Saved, Removed }

    /// <summary>
    /// Where the owner types the Fidelity sign-in that automatic sync uses. The values leave
    /// this window only through <see cref="Username"/> / <see cref="Password"/>, which the
    /// view model encrypts (DPAPI, current Windows user) before anything is written to disk.
    /// </summary>
    public partial class FidelityLoginWindow : Window
    {
        public FidelityLoginResult Result { get; private set; } = FidelityLoginResult.Cancel;
        public string Username => UsernameBox.Text.Trim();
        public string Password => PasswordBox.Password;

        public FidelityLoginWindow(string currentUsername, bool isSaved, string note)
        {
            InitializeComponent();
            UsernameBox.Text = currentUsername;
            RemoveButton.Visibility = isSaved ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = !string.IsNullOrEmpty(note) ? note
                : isSaved ? "A sign-in is saved. Type the password again to replace it, or remove it to turn automatic sign-in off."
                : string.Empty;
            Loaded += (_, _) => { if (string.IsNullOrEmpty(UsernameBox.Text)) UsernameBox.Focus(); else PasswordBox.Focus(); };
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(Username)) { StatusText.Text = "Enter your Fidelity username."; return; }
            if (string.IsNullOrEmpty(Password)) { StatusText.Text = "Enter your Fidelity password."; return; }
            Result = FidelityLoginResult.Saved;
            DialogResult = true;
            Close();
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            Result = FidelityLoginResult.Removed;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Result = FidelityLoginResult.Cancel;
            DialogResult = false;
            Close();
        }
    }
}
