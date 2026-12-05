/* RAGEFORGE - RAD Video Tools (Bink 2) Setup Dialog */

using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RageForge.Gui.Models;

namespace RageForge.Gui.Views;

public partial class RadVideoSetupDialog : Window
{
    public RadVideoSetupDialog() : this(simulateMissing: false, initialWarning: null)
    {
    }

    public RadVideoSetupDialog(bool simulateMissing = false, string? initialWarning = null)
    {
        InitializeComponent();

        UrlText.Text = ToolPaths.RadVideoDownloadUrl;
        DontShowAgainCheck.IsChecked = ToolPaths.IsRadVideoPromptDismissed();

        if (!string.IsNullOrWhiteSpace(initialWarning))
        {
            StatusText.Text = $"[!] {initialWarning}";
            StatusText.Foreground = Brush.Parse("#FFEF4444");
            CloseButton.Content = "Later";
        }
        else
        {
            UpdateStatus(simulateMissing ? null : ToolPaths.FindRadVideo());
        }

        DownloadButton.Click += (_, _) => OpenDownloadPage();
        LocateButton.Click += async (_, _) => await LocateAsync();
        RescanButton.Click += async (_, _) => await RescanAsync();
        CloseButton.Click += (_, _) => Close();
        Closing += (_, _) => ToolPaths.SetRadVideoPromptDismissed(DontShowAgainCheck.IsChecked == true);
    }

    private void UpdateStatus(string? radPath)
    {
        if (!string.IsNullOrEmpty(radPath))
        {
            StatusText.Text = $"[OK] Found: {radPath}";
            StatusText.Foreground = Brush.Parse("#FF22C55E");
            CloseButton.Content = "Done";
        }
        else
        {
            StatusText.Text = "[!] radvideo64.exe was not found on your system.";
            StatusText.Foreground = Brush.Parse("#FFF59E0B");
            CloseButton.Content = "Later";
        }
    }

    private void OpenDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(ToolPaths.RadVideoDownloadUrl) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"[!] Could not open browser: {ex.Message}";
            StatusText.Foreground = Brush.Parse("#FFEF4444");
        }
    }

    private async Task LocateAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select installed radvideo64.exe (not the installer)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("RAD Video Tools (radvideo64.exe)") { Patterns = ["radvideo64.exe"] },
                new FilePickerFileType("Executable files (*.exe)") { Patterns = ["*.exe"] },
            ],
        });
        if (files.Count == 0) return;
        if (files[0].TryGetLocalPath() is not { } path)
        {
            StatusText.Text = "[!] Pick an executable on a local or mapped drive.";
            StatusText.Foreground = Brush.Parse("#FFEF4444");
            return;
        }
        var (isValid, warning) = ToolPaths.ValidateRadVideoSelection(path);
        if (!isValid)
        {
            StatusText.Text = $"[!] {warning}";
            StatusText.Foreground = Brush.Parse("#FFEF4444");
            CloseButton.Content = "Later";
            return;
        }
        ToolPaths.SetRadVideoPath(path);
        UpdateStatus(path);
    }

    private async Task RescanAsync()
    {
        RescanButton.IsEnabled = false;
        try
        {
            var found = await Task.Run(ToolPaths.FindRadVideo);
            UpdateStatus(found);
        }
        finally
        {
            RescanButton.IsEnabled = true;
        }
    }
}
