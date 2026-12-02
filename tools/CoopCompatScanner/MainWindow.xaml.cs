using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace CoopCompatScanner;

/// <summary>The Coop Compat Scanner window: it hosts the view and gives its logic the folder dialog, clipboard and thread.</summary>
public partial class MainWindow : Window, IScannerShell
{
    /// <summary>Opens the window on this PC's folders and the saved picks.</summary>
    public MainWindow()
    {
        InitializeComponent();
        var path = ScannerSettings.DefaultPath;
        View.DataContext = new ScannerViewModel(new ScanEngine(), this, ScannerSettings.Load(path), path);
    }

    /// <inheritdoc />
    public string? PickFolder(string title, string? startFolder)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder)) dialog.InitialDirectory = startFolder;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    /// <inheritdoc />
    public bool CopyText(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            return true;
        }
        // Another program holding the clipboard open.
        catch (ExternalException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Post(Action action) => Dispatcher.BeginInvoke(action);
}
