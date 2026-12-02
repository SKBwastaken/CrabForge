/* RAGEFORGE - Keybindings Dialog */

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RageForge.Gui.Models;

namespace RageForge.Gui.Views;

public partial class KeybindingsDialog : Window
{
    private string? _capturing;

    public KeybindingsDialog()
    {
        InitializeComponent();
        BtnPrevFile.Click += (_, _) => BeginCapture("PrevFile", BtnPrevFile);
        BtnNextFile.Click += (_, _) => BeginCapture("NextFile", BtnNextFile);
        BtnPrevSub.Click += (_, _) => BeginCapture("PrevSubItem", BtnPrevSub);
        BtnNextSub.Click += (_, _) => BeginCapture("NextSubItem", BtnNextSub);
        BtnPlayPause.Click += (_, _) => BeginCapture("PlayPause", BtnPlayPause);
        BtnMute.Click += (_, _) => BeginCapture("ToggleMute", BtnMute);
        BtnRandomAsset.Click += (_, _) => BeginCapture("RandomAsset", BtnRandomAsset);
        ResetButton.Click += (_, _) =>
        {
            _capturing = null;
            KeybindingsStore.Shared.ResetDefaults();
            RefreshLabels();
        };
        CloseButton.Click += (_, _) => Close();
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
        RefreshLabels();
    }

    private void BeginCapture(string slot, Button btn)
    {
        RefreshLabels();
        _capturing = slot;
        btn.Content = "Press a key...";
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capturing is null) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            _capturing = null;
            RefreshLabels();
            return;
        }
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        var c = KeybindingsStore.Shared.Current;
        var keyName = e.Key.ToString();
        var updated = _capturing switch
        {
            "PrevFile" => c with { PrevFile = keyName },
            "NextFile" => c with { NextFile = keyName },
            "PrevSubItem" => c with { PrevSubItem = keyName },
            "NextSubItem" => c with { NextSubItem = keyName },
            "PlayPause" => c with { PlayPause = keyName },
            "ToggleMute" => c with { ToggleMute = keyName },
            "RandomAsset" => c with { RandomAsset = keyName },
            _ => c,
        };
        _capturing = null;
        KeybindingsStore.Shared.Update(updated);
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        var s = KeybindingsStore.Shared;
        BtnPrevFile.Content = s.PrevFile.ToString();
        BtnNextFile.Content = s.NextFile.ToString();
        BtnPrevSub.Content = s.PrevSubItem.ToString();
        BtnNextSub.Content = s.NextSubItem.ToString();
        BtnPlayPause.Content = s.PlayPause.ToString();
        BtnMute.Content = s.ToggleMute.ToString();
        BtnRandomAsset.Content = s.RandomAsset.ToString();
    }
}
