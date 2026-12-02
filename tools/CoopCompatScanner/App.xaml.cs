using System.Windows;
using System.Windows.Threading;

namespace CoopCompatScanner;

/// <summary>
/// Starts the Coop Compat Scanner window. With <c>--render &lt;folder&gt;</c> it opens no window: it draws the window's
/// states from sample data into PNG files in that folder and exits (see README.md).
/// </summary>
public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        if (e.Args.Length == 2 && e.Args[0] == "--render")
        {
            Shutdown(RenderSamples.Run(e.Args[1]));
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        new MainWindow().Show();
    }

    /// <summary>A fault in the window's own code is shown and the window stays open, so results on screen are not lost.</summary>
    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        MessageBox.Show("Something went wrong in the scanner. " + e.Exception.Message, "Coop Compat Scanner",
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
