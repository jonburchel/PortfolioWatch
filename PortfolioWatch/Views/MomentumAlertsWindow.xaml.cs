using System.Windows;

namespace PortfolioWatch.Views
{
    public partial class MomentumAlertsWindow : Window
    {
        public MomentumAlertsWindow()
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
