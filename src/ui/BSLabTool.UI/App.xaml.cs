using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using BSLabTool.UI.Auth;
using Velopack;

namespace BSLabTool.UI
{
    public partial class App : Application
    {
        // Velopack requires the update hooks to run before WPF creates any window.
        // With App.xaml set to Page, this Main is the only entry point.
        [STAThread]
        private static void Main(string[] args)
        {
            VelopackApp.Build().Run();
            LogVelopackStartup();

            App app = new();
            app.InitializeComponent();
            app.Run();
        }

        private static void LogVelopackStartup()
        {
            const string line = "[VELOPACK] VelopackApp initialized.";
            Console.WriteLine(line);
            Trace.WriteLine(line);
            try
            {
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "velopack.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}");
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Layer 1: Dispatcher Unhandled Exceptions (UI Thread)
            DispatcherUnhandledException += (s, args) =>
            {
                LogCrash("DispatcherUnhandledException", args.Exception);
                MessageBox.Show($"Application Notice:\n\n{args.Exception.Message}\n\nDetails saved to crash.log", "BS Lab Tool Enterprise", MessageBoxButton.OK, MessageBoxImage.Warning);
                args.Handled = true;
            };

            // Layer 2: Non-UI / ThreadPool / Background Worker Thread Exceptions
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    LogCrash("AppDomainUnhandledException", ex);
                }
            };

            // Layer 3: Unobserved Task Exceptions (Background Task.Run async faults)
            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                LogCrash("UnobservedTaskException", args.Exception);
                args.SetObserved();
            };

            // Layer 4: Supabase Auth & offline lease engine
            bool allowLaunch = false;
            var offlineStatus = LocalLicenseManager.ValidateOfflineStatus();

            if (offlineStatus.IsAllowedToProceed && offlineStatus.License != null && offlineStatus.License.RememberMe)
            {
                allowLaunch = true;

                // Silently auto-renew the offline lease if connected to internet
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2000);
                    await new SupabaseAuthService().TryAutoRenewLeaseAsync();
                });
            }
            else
            {
                // Show Login & Registration Card Dialog
                var loginWindow = new LoginWindow();
                bool? result = loginWindow.ShowDialog();
                if (result == true)
                {
                    allowLaunch = true;
                }
            }

            if (allowLaunch)
            {
                var mainWindow = new MainWindow();
                MainWindow = mainWindow;
                mainWindow.Show();
            }
            else
            {
                Shutdown();
            }
        }

        private static void LogCrash(string source, Exception ex)
        {
            try
            {
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log");
                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}]\n{ex}\n══════════════════════════════════════════════════════════════\n";
                File.AppendAllText(logPath, entry);
            }
            catch { }
        }
    }
}
