using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.DependencyInjection;
using NLog;
using Windows.System;
using Windows.Win32;
using Button = System.Windows.Controls.Button;
using FormsApplication = System.Windows.Forms.Application;
using PowerState = System.Windows.Forms.PowerState;

namespace EverythingToolbar.Controls
{
    public partial class PowerBar
    {
        private static readonly ILogger Logger = ToolbarLogger.GetLogger<PowerBar>();

        private readonly SearchWindowController _controller = Ioc.Default.GetRequiredService<SearchWindowController>();

        public PowerBar()
        {
            InitializeComponent();
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;

            try
            {
                var users = await User.FindAllAsync(UserType.LocalUser, UserAuthenticationStatus.LocallyAuthenticated);
                var user = users.First();
                UserDisplayName.Text = (string)await user.GetPropertyAsync(KnownUserProperties.DisplayName);

                if (await user.GetPictureAsync(UserPictureSize.Size64x64) is not { } picture)
                    return;

                using var stream = (await picture.OpenReadAsync()).AsStreamForRead();
                UserPicture.ImageSource = BitmapFrame.Create(
                    stream,
                    BitmapCreateOptions.None,
                    BitmapCacheOption.OnLoad
                );
            }
            catch (Exception ex)
            {
                // Unhandled, this would take the whole app down
                Logger.Error(ex, "Failed to load the user's name and picture.");
            }
        }

        private void OpenPowerMenu(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            button.ContextMenu!.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Top;
            button.ContextMenu.IsOpen = true;
        }

        private void OnLockClicked(object sender, RoutedEventArgs e)
        {
            _controller.Hide();
            if (!PInvoke.LockWorkStation())
                Logger.Error("Failed to lock the PC.");
        }

        private void OnSleepClicked(object sender, RoutedEventArgs e)
        {
            _controller.Hide();

            // Blocks until the PC wakes up. Our windows must keep answering the suspend broadcast meanwhile.
            Task.Run(() =>
            {
                if (!FormsApplication.SetSuspendState(PowerState.Suspend, false, false))
                    Logger.Error("Failed to put the PC to sleep.");
            });
        }

        private void OnRestartClicked(object sender, RoutedEventArgs e) => RunShutdown("/r /t 0");

        private void OnShutDownClicked(object sender, RoutedEventArgs e) => RunShutdown("/s /t 0");

        // Without /f, apps with unsaved work can still hold the shutdown up
        private async void RunShutdown(string arguments)
        {
            _controller.Hide();

            using var process = Process.Start(
                new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
                {
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                }
            )!;
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            // Windows refuses, for example, while someone else is signed in
            if (process.ExitCode != 0)
                await FluentMessageBox.CreateError(error, Properties.Resources.MessageBoxErrorTitle).ShowDialogAsync();
        }
    }
}
