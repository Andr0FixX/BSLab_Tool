using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace BSLabTool.UI.Views
{
    /// <summary>
    /// Interaction logic for CloudResellerPortalWindow.xaml
    /// Cloud Credits Wallet, Server Auth API Gateway & Reseller Sub-Account Hub.
    /// </summary>
    public partial class CloudResellerPortalWindow : Window
    {
        private const string WalletServiceUnavailable = "The reseller credit ledger backend is not configured in this build. No balance was fetched and no transfer was made.";

        public CloudResellerPortalWindow()
        {
                        InitializeComponent();
            TxtCreditBalance.Text = "SERVICE NOT CONFIGURED";
        }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            Close();
        }


        private void OnRefreshBalanceClicked(object sender, RoutedEventArgs e)
        {
            TxtCreditBalance.Text = "SERVICE NOT CONFIGURED";
            MessageBox.Show(WalletServiceUnavailable, "Wallet unavailable",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnBuyCreditsWhatsAppClicked(object sender, RoutedEventArgs e)
        {
            string url = "https://wa.me/923000000000?text=Hello%20BSLab%20Master%20Admin!%20I%20want%20to%20purchase%20Cloud%20Server%20Credits%20for%20my%20BS%20Lab%20Tool%20PRO%20Account.";
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open browser: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnBuyCreditsCryptoClicked(object sender, RoutedEventArgs e)
        {
            string url = "http://localhost:8080/";
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open billing portal: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private void OnTransferCreditsClicked(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(WalletServiceUnavailable + "\n\nNo transaction id was issued.",
                "Transfer unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void OnTopUpSubAccountClicked(object sender, RoutedEventArgs e)
        {
            TxtTransferCredits.Text = "50";
            MessageBox.Show("Pre-filled 50 Credits for instant transfer. Click 'TRANSFER CREDITS' to finalize.", "Quick Top-Up", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
