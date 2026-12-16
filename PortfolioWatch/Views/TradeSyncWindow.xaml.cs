using System.Windows;

namespace PortfolioWatch.Views
{
    public partial class TradeSyncWindow : Window
    {
        public TradeSyncWindow()
        {
            InitializeComponent();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
