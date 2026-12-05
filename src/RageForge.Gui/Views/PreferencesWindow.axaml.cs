/* RAGEFORGE - Central Preferences / Settings Window */

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RageForge.Gui.Models;
using RageForge.Gui.ViewModels;

namespace RageForge.Gui.Views;

public enum PreferencesSection
{
    Appearance,
    TagPacks,
    Keybindings,
    Presets,
    Tools,
    About,
}

public sealed record PreferencesCallbacks(
    Func<Task> ImportTagPackAsync,
    Func<Task> ExportTagPackAsync,
    Func<Task> LoadHashNamesAsync,
    Func<Task> SetupRadVideoAsync,
    Action ClearThumbCache,
    Func<Task> OpenChangelogAsync);

public sealed record PresetListItem(TagPreset Preset)
{
    public string Name => Preset.Name;
    public bool HasKeybind => !string.IsNullOrWhiteSpace(Preset.Keybind);
    public string KeybindText => Preset.Keybind ?? string.Empty;
    public bool HasColor => !string.IsNullOrWhiteSpace(Preset.ColorHex) && Preset.ColorHex != PresetStore.ClearColorToken;
    public IBrush ColorBrush => HasColor
        ? new SolidColorBrush(Color.Parse(Preset.ColorHex!))
        : Brushes.Transparent;
}

public sealed record PresetColorOption(string Label, string? Value)
{
    public bool HasSwatch => !string.IsNullOrWhiteSpace(Value) && Value != PresetStore.ClearColorToken;
    public IBrush Swatch => HasSwatch
        ? new SolidColorBrush(Color.Parse(Value!))
        : Brushes.Transparent;
}

public partial class PreferencesWindow : Window
{
    private static readonly (string Label, string Param, string Hex)[] AccentOptions =
    [
        ("Blue", "#3B82F6", "#3B82F6"),
        ("Coral", "#EF4444", "#EF4444"),
        ("Emerald", "#10B981", "#10B981"),
        ("Violet", "#8B5CF6", "#8B5CF6"),
        ("Amber", "#F59E0B", "#F59E0B"),
        ("Teal", "#14B8A6", "#14B8A6"),
        ("Pink", "#EC4899", "#EC4899"),
        ("Cyan", "#06B6D4", "#06B6D4"),
        ("Gaming.", "GAMING", "#EC4899"),
    ];

    private static readonly (string Label, string? Hex)[] BackgroundOptions =
    [
        ("Default", null),
        ("OLED Black", "#0B0B0D"),
        ("Midnight", "#101522"),
        ("Slate", "#161B22"),
        ("Deep Plum", "#181120"),
        ("Forest", "#101A16"),
        ("Charcoal", "#1C1917"),
    ];

    private readonly MainViewModel? _vm;
    private readonly PreferencesCallbacks _cb;
    private readonly List<PresetColorOption> _presetColorOptions;
    private bool _updatingUi;
    private string? _capturingKeySlot;
    private string? _editingPresetId;
    private string? _capturedPresetKeybind;
    private bool _capturingPresetKey;

    public PreferencesWindow()
        : this(null!, new PreferencesCallbacks(
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => { },
            () => Task.CompletedTask))
    {
    }

    public PreferencesWindow(MainViewModel vm, PreferencesCallbacks callbacks, PreferencesSection initialSection = PreferencesSection.Appearance)
    {
        _vm = vm;
        _cb = callbacks;

        InitializeComponent();

        CloseButton.Click += (_, _) => Close();

        // Sidebar navigation
        NavAppearance.IsCheckedChanged += (_, _) => { if (NavAppearance.IsChecked == true) ShowSection(PreferencesSection.Appearance); };
        NavTagPacks.IsCheckedChanged += (_, _) => { if (NavTagPacks.IsChecked == true) ShowSection(PreferencesSection.TagPacks); };
        NavKeybindings.IsCheckedChanged += (_, _) => { if (NavKeybindings.IsChecked == true) ShowSection(PreferencesSection.Keybindings); };
        NavPresets.IsCheckedChanged += (_, _) => { if (NavPresets.IsChecked == true) ShowSection(PreferencesSection.Presets); };
        NavTools.IsCheckedChanged += (_, _) => { if (NavTools.IsChecked == true) ShowSection(PreferencesSection.Tools); };
        NavAbout.IsCheckedChanged += (_, _) => { if (NavAbout.IsChecked == true) ShowSection(PreferencesSection.About); };

        // Appearance wiring
        ChkDarkTheme.IsCheckedChanged += (_, _) =>
        {
            if (!_updatingUi && _vm is not null)
                _vm.IsDark = ChkDarkTheme.IsChecked == true;
        };
        ChkAutoFitColumns.IsCheckedChanged += (_, _) =>
        {
            if (!_updatingUi && _vm is not null)
                _vm.AutoFitColumns = ChkAutoFitColumns.IsChecked == true;
        };
        RbHover140.IsCheckedChanged += (_, _) => { if (!_updatingUi && RbHover140.IsChecked == true) _vm?.SetHoverPreviewSizeCommand.Execute("140"); };
        RbHover200.IsCheckedChanged += (_, _) => { if (!_updatingUi && RbHover200.IsChecked == true) _vm?.SetHoverPreviewSizeCommand.Execute("200"); };
        RbHover280.IsCheckedChanged += (_, _) => { if (!_updatingUi && RbHover280.IsChecked == true) _vm?.SetHoverPreviewSizeCommand.Execute("280"); };
        RbHover360.IsCheckedChanged += (_, _) => { if (!_updatingUi && RbHover360.IsChecked == true) _vm?.SetHoverPreviewSizeCommand.Execute("360"); };

        AccentColorPicker.ColorChanged += color =>
        {
            string hex = ToHex(color);
            _updatingUi = true;
            CustomAccentHexBox.Text = hex;
            CustomAccentPreview.Background = new SolidColorBrush(color);
            _updatingUi = false;
            App.ApplyAccentColor(hex, persist: false);
        };
        AccentColorPicker.ColorCommitted += color =>
        {
            string hex = ToHex(color);
            _vm?.SetAccentColorCommand.Execute(hex);
            RebuildAppearance();
            SetStatus($"Accent color set to {hex}.");
        };

        CustomAccentHexBox.TextChanged += (_, _) => UpdateHexPreview(CustomAccentHexBox.Text, CustomAccentPreview);
        ApplyCustomAccentButton.Click += (_, _) => ApplyCustomAccentHex();
        ResetAccentButton.Click += (_, _) =>
        {
            CustomAccentPickerPanel.IsVisible = false;
            _vm?.SetAccentColorCommand.Execute(App.DefaultAccentHex);
            RebuildAppearance();
            SetStatus("Accent color reset to default.");
        };

        BackgroundColorPicker.ColorChanged += color =>
        {
            string hex = ToHex(color);
            _updatingUi = true;
            CustomBgHexBox.Text = hex;
            CustomBgPreview.Background = new SolidColorBrush(color);
            _updatingUi = false;
            App.ApplyBackgroundColor(hex, persist: false);
        };
        BackgroundColorPicker.ColorCommitted += color =>
        {
            string hex = ToHex(color);
            App.ApplyBackgroundColor(hex, persist: true);
            RebuildAppearance();
            SetStatus($"Background color set to {hex}.");
        };

        CustomBgHexBox.TextChanged += (_, _) => UpdateHexPreview(CustomBgHexBox.Text, CustomBgPreview);
        ApplyCustomBgButton.Click += (_, _) => ApplyCustomBackgroundHex();
        ResetBgButton.Click += (_, _) =>
        {
            CustomBgPickerPanel.IsVisible = false;
            App.ApplyBackgroundColor(null, persist: true);
            RebuildAppearance();
            SetStatus("Background color reset to theme default.");
        };

        // Tag Packs wiring
        ImportPackButton.Click += async (_, _) =>
        {
            await _cb.ImportTagPackAsync();
            RebuildTagPacks();
        };
        ExportPackButton.Click += async (_, _) => await _cb.ExportTagPackAsync();
        EnableAllPacksButton.Click += (_, _) => TagPackOverlayStore.Shared.SetAllPacksEnabled(true);
        DisableAllPacksButton.Click += (_, _) => TagPackOverlayStore.Shared.SetAllPacksEnabled(false);
        EnableAllCatsButton.Click += (_, _) => TagVisibilitySettings.Shared.SetAllCategoriesEnabled(true);
        DisableAllCatsButton.Click += (_, _) => TagVisibilitySettings.Shared.SetAllCategoriesEnabled(false);
        ChkShowNames.IsCheckedChanged += (_, _) =>
        {
            if (!_updatingUi)
                TagVisibilitySettings.Shared.ShowCustomNames = ChkShowNames.IsChecked == true;
        };
        ChkShowColors.IsCheckedChanged += (_, _) =>
        {
            if (!_updatingUi)
                TagVisibilitySettings.Shared.ShowColorTags = ChkShowColors.IsChecked == true;
        };

        // Keybindings wiring
        BtnPrevFile.Click += (_, _) => BeginKeyCapture("PrevFile", BtnPrevFile);
        BtnNextFile.Click += (_, _) => BeginKeyCapture("NextFile", BtnNextFile);
        BtnPrevSub.Click += (_, _) => BeginKeyCapture("PrevSubItem", BtnPrevSub);
        BtnNextSub.Click += (_, _) => BeginKeyCapture("NextSubItem", BtnNextSub);
        BtnPlayPause.Click += (_, _) => BeginKeyCapture("PlayPause", BtnPlayPause);
        BtnMute.Click += (_, _) => BeginKeyCapture("ToggleMute", BtnMute);
        BtnRandomAsset.Click += (_, _) => BeginKeyCapture("RandomAsset", BtnRandomAsset);
        ResetKeybindingsButton.Click += (_, _) =>
        {
            _capturingKeySlot = null;
            KeybindingsStore.Shared.ResetDefaults();
            RefreshKeybindings();
            SetStatus("Keybindings reset to defaults.");
        };
        AddHandler(KeyDownEvent, OnPreferencesKeyDown, RoutingStrategies.Tunnel);

        // Presets inline editor wiring
        _presetColorOptions =
        [
            new PresetColorOption("Keep Current", null),
            new PresetColorOption("Clear Color", PresetStore.ClearColorToken),
            ..PresetStore.ColorOptions.Select(c => new PresetColorOption(c.Name, c.Hex)),
        ];
        PresetColorCombo.ItemsSource = _presetColorOptions;
        PresetColorCombo.SelectedIndex = 0;

        PresetList.SelectionChanged += (_, _) =>
        {
            if (!_updatingUi && PresetList.SelectedItem is PresetListItem item)
                LoadPresetIntoEditor(item.Preset);
        };
        PresetNewButton.Click += (_, _) => StartNewPreset();
        PresetDeleteButton.Click += (_, _) => DeleteSelectedPreset();
        PresetKeybindButton.Click += (_, _) =>
        {
            _capturingKeySlot = null;
            _capturingPresetKey = true;
            PresetKeybindButton.Content = "Press a key combo (Esc to cancel)...";
        };
        PresetClearKeyButton.Click += (_, _) =>
        {
            _capturingPresetKey = false;
            _capturedPresetKeybind = null;
            RefreshPresetKeyButtonText();
        };
        PresetSaveButton.Click += (_, _) => SaveCurrentPreset();

        // Tools wiring
        SetupRadVideoButton.Click += async (_, _) =>
        {
            await _cb.SetupRadVideoAsync();
            RefreshTools();
        };
        LoadHashNamesButton.Click += async (_, _) => await _cb.LoadHashNamesAsync();
        ClearThumbCacheButton.Click += (_, _) =>
        {
            _cb.ClearThumbCache();
            SetStatus(_vm?.Status ?? "Thumbnail cache cleared.");
        };

        // About / Updates wiring (2-stage: Download & Inspect -> Explicit Install & Restart)
        CheckUpdatesButton.Click += (_, _) =>
        {
            _vm?.CheckForUpdateManualCommand.Execute(null);
            RefreshAbout();
        };
        DownloadUpdateButton.Click += (_, _) => _vm?.DownloadUpdateCommand.Execute(null);
        OpenUpdateFolderButton.Click += (_, _) => _vm?.OpenStagedUpdateFolderCommand.Execute(null);
        InstallUpdateButton.Click += (_, _) => _vm?.ApplyStagedUpdateCommand.Execute(null);
        OpenChangelogButton.Click += async (_, _) => await _cb.OpenChangelogAsync();
        JoinDiscordButton.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://discord.gg/9R5S44kSKE")
                {
                    UseShellExecute = true,
                });
            }
            catch { }
        };

        // Live refresh subscriptions
        TagPackOverlayStore.Shared.Changed += OnExternalChanged;
        TagVisibilitySettings.Shared.Changed += OnExternalChanged;
        PresetStore.Shared.Changed += OnExternalChanged;
        ToolPaths.Changed += OnExternalChanged;
        if (_vm is not null)
            _vm.PropertyChanged += OnVmPropertyChanged;
        Closed += (_, _) =>
        {
            TagPackOverlayStore.Shared.Changed -= OnExternalChanged;
            TagVisibilitySettings.Shared.Changed -= OnExternalChanged;
            PresetStore.Shared.Changed -= OnExternalChanged;
            ToolPaths.Changed -= OnExternalChanged;
            if (_vm is not null)
                _vm.PropertyChanged -= OnVmPropertyChanged;
        };

        RebuildAll();
        SelectSection(initialSection);
    }

    public void SelectSection(PreferencesSection section)
    {
        NavAppearance.IsChecked = section == PreferencesSection.Appearance;
        NavTagPacks.IsChecked = section == PreferencesSection.TagPacks;
        NavKeybindings.IsChecked = section == PreferencesSection.Keybindings;
        NavPresets.IsChecked = section == PreferencesSection.Presets;
        NavTools.IsChecked = section == PreferencesSection.Tools;
        NavAbout.IsChecked = section == PreferencesSection.About;
        ShowSection(section);
    }

    private void ShowSection(PreferencesSection section)
    {
        _capturingKeySlot = null;
        _capturingPresetKey = false;
        PageAppearance.IsVisible = section == PreferencesSection.Appearance;
        PageTagPacks.IsVisible = section == PreferencesSection.TagPacks;
        PageKeybindings.IsVisible = section == PreferencesSection.Keybindings;
        PagePresets.IsVisible = section == PreferencesSection.Presets;
        PageTools.IsVisible = section == PreferencesSection.Tools;
        PageAbout.IsVisible = section == PreferencesSection.About;
    }

    private void SetStatus(string text)
    {
        StatusText.Text = text;
        if (_vm is not null)
            _vm.Status = text;
    }

    private void OnExternalChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(RebuildAll);

    private void RebuildAll()
    {
        RebuildAppearance();
        RebuildTagPacks();
        RebuildVisibility();
        RefreshKeybindings();
        RebuildPresetsPreview();
        RefreshTools();
        RefreshAbout();
    }

    private void RebuildAppearance()
    {
        if (_vm is null) return;
        _updatingUi = true;
        try
        {
            ChkDarkTheme.IsChecked = _vm.IsDark;
            ChkAutoFitColumns.IsChecked = _vm.AutoFitColumns;
            RbHover140.IsChecked = _vm.IsPreviewSmall;
            RbHover200.IsChecked = _vm.IsPreviewMedium;
            RbHover280.IsChecked = _vm.IsPreviewLarge;
            RbHover360.IsChecked = _vm.IsPreviewXLarge;

            string savedAccent = App.LoadSavedAccentHex();
            bool isGaming = savedAccent.Equals(App.GamingAccentKey, StringComparison.OrdinalIgnoreCase);
            bool accentMatchesPreset = AccentOptions.Any(o => o.Param.Equals(savedAccent, StringComparison.OrdinalIgnoreCase));

            AccentSwatchesWrap.Children.Clear();
            foreach (var (label, param, hex) in AccentOptions)
            {
                string capturedParam = param;
                bool isSelected = savedAccent.Equals(capturedParam, StringComparison.OrdinalIgnoreCase);

                var dot = new Border
                {
                    Width = 12,
                    Height = 12,
                    CornerRadius = new CornerRadius(6),
                    Background = capturedParam == "GAMING"
                        ? new LinearGradientBrush
                        {
                            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                            GradientStops =
                            [
                                new GradientStop(Color.Parse("#EF4444"), 0),
                                new GradientStop(Color.Parse("#10B981"), 0.5),
                                new GradientStop(Color.Parse("#3B82F6"), 1),
                            ],
                        }
                        : new SolidColorBrush(Color.Parse(hex)),
                    VerticalAlignment = VerticalAlignment.Center,
                };

                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                content.Children.Add(dot);
                content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });

                var btn = new Button
                {
                    Content = content,
                    Height = 28,
                    Padding = new Thickness(10, 0),
                    Margin = new Thickness(0, 0, 6, 6),
                };
                btn.Classes.Add(isSelected ? "accent" : "compact");
                btn.Click += (_, _) =>
                {
                    CustomAccentPickerPanel.IsVisible = false;
                    _vm.SetAccentColorCommand.Execute(capturedParam);
                    RebuildAppearance();
                    SetStatus($"Accent color set to {label}.");
                };
                AccentSwatchesWrap.Children.Add(btn);
            }

            var customAccentBtn = new Button
            {
                Content = "Custom...",
                Height = 28,
                Padding = new Thickness(10, 0),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 12,
            };
            customAccentBtn.Classes.Add((!accentMatchesPreset || CustomAccentPickerPanel.IsVisible) ? "accent" : "compact");
            customAccentBtn.Click += (_, _) =>
            {
                CustomAccentPickerPanel.IsVisible = !CustomAccentPickerPanel.IsVisible;
                RebuildAppearance();
            };
            AccentSwatchesWrap.Children.Add(customAccentBtn);

            string accentHex = isGaming ? App.DefaultAccentHex : savedAccent;
            if (Color.TryParse(accentHex, out var accentColor))
            {
                AccentColorPicker.SelectedColor = accentColor;
                CustomAccentPreview.Background = new SolidColorBrush(accentColor);
            }
            CustomAccentHexBox.Text = accentHex;

            string? savedBg = App.LoadSavedBackgroundHex();
            bool bgMatchesPreset = string.IsNullOrWhiteSpace(savedBg)
                || BackgroundOptions.Any(o => o.Hex is not null && o.Hex.Equals(savedBg, StringComparison.OrdinalIgnoreCase));

            BackgroundSwatchesWrap.Children.Clear();
            foreach (var (label, hex) in BackgroundOptions)
            {
                string? capturedHex = hex;
                bool isSelected = capturedHex is null
                    ? string.IsNullOrWhiteSpace(savedBg)
                    : string.Equals(savedBg, capturedHex, StringComparison.OrdinalIgnoreCase);

                var dot = new Border
                {
                    Width = 12,
                    Height = 12,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.Parse("#66808080")),
                    Background = new SolidColorBrush(Color.Parse(capturedHex ?? (_vm.IsDark ? "#18181A" : "#FFFFFF"))),
                    VerticalAlignment = VerticalAlignment.Center,
                };

                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                content.Children.Add(dot);
                content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });

                var btn = new Button
                {
                    Content = content,
                    Height = 28,
                    Padding = new Thickness(10, 0),
                    Margin = new Thickness(0, 0, 6, 6),
                };
                btn.Classes.Add(isSelected ? "accent" : "compact");
                btn.Click += (_, _) =>
                {
                    CustomBgPickerPanel.IsVisible = false;
                    App.ApplyBackgroundColor(capturedHex, persist: true);
                    RebuildAppearance();
                    SetStatus(capturedHex is null ? "Background color reset to default." : $"Background color set to {label} ({capturedHex}).");
                };
                BackgroundSwatchesWrap.Children.Add(btn);
            }

            var customBgBtn = new Button
            {
                Content = "Custom...",
                Height = 28,
                Padding = new Thickness(10, 0),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 12,
            };
            customBgBtn.Classes.Add((!bgMatchesPreset || CustomBgPickerPanel.IsVisible) ? "accent" : "compact");
            customBgBtn.Click += (_, _) =>
            {
                CustomBgPickerPanel.IsVisible = !CustomBgPickerPanel.IsVisible;
                RebuildAppearance();
            };
            BackgroundSwatchesWrap.Children.Add(customBgBtn);

            string bgHex = savedBg ?? (_vm.IsDark ? "#18181A" : "#FFFFFF");
            if (Color.TryParse(bgHex, out var bgColor))
            {
                BackgroundColorPicker.SelectedColor = bgColor;
                CustomBgPreview.Background = new SolidColorBrush(bgColor);
            }
            CustomBgHexBox.Text = bgHex;
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static void UpdateHexPreview(string? text, Border preview)
    {
        if (TryNormalizeHex(text, out var normalized) && Color.TryParse(normalized, out var color))
            preview.Background = new SolidColorBrush(color);
        else
            preview.Background = Brushes.Transparent;
    }

    private static bool TryNormalizeHex(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length is not (7 or 9)) return false;
        if (!Color.TryParse(s, out var c)) return false;
        normalized = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        return true;
    }

    private void ApplyCustomAccentHex()
    {
        if (!TryNormalizeHex(CustomAccentHexBox.Text, out var hex))
        {
            SetStatus("Invalid accent hex color (use #RRGGBB, e.g. #FF5500).");
            return;
        }
        _vm?.SetAccentColorCommand.Execute(hex);
        RebuildAppearance();
        SetStatus($"Custom accent color set to {hex}.");
    }

    private void ApplyCustomBackgroundHex()
    {
        if (!TryNormalizeHex(CustomBgHexBox.Text, out var hex))
        {
            SetStatus("Invalid background hex color (use #RRGGBB, e.g. #101522).");
            return;
        }
        App.ApplyBackgroundColor(hex, persist: true);
        RebuildAppearance();
        SetStatus($"Custom background color set to {hex}.");
    }

    private void RebuildTagPacks()
    {
        var packs = TagPackOverlayStore.Shared.Packs;
        int active = packs.Count(p => p.Enabled);
        PacksHeaderText.Text = packs.Count == 0
            ? "Installed Tag Packs (0)"
            : $"Installed Tag Packs ({active} / {packs.Count} active)";

        EnableAllPacksButton.IsEnabled = packs.Count > 0;
        DisableAllPacksButton.IsEnabled = packs.Count > 0;

        PacksListPanel.Children.Clear();
        if (packs.Count == 0)
        {
            PacksListPanel.Children.Add(new TextBlock
            {
                Text = "No toggleable tag packs installed yet. Click 'Import Pack / Transcripts...' to load a CrabForge tag pack (.json) or video_transcripts.json.",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.7,
                Margin = new Thickness(2, 4, 2, 4),
            });
            return;
        }

        foreach (var pack in packs)
        {
            var packId = pack.Id;
            var packName = pack.Name;

            var parts = new List<string>();
            if (pack.LabelCount > 0) parts.Add($"{pack.LabelCount:N0} labels");
            if (pack.ColorCount > 0) parts.Add($"{pack.ColorCount:N0} colors");
            if (pack.NoteCount > 0) parts.Add($"{pack.NoteCount:N0} notes");
            if (pack.TranscriptCount > 0) parts.Add($"{pack.TranscriptCount:N0} transcripts");
            string summary = parts.Count > 0 ? string.Join(" · ", parts) : "Empty pack";

            var toggle = new CheckBox
            {
                IsChecked = pack.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
            };
            toggle.IsCheckedChanged += (_, _) =>
            {
                bool on = toggle.IsChecked == true;
                TagPackOverlayStore.Shared.SetPackEnabled(packId, on);
                SetStatus(on ? $"Enabled tag pack '{packName}'." : $"Disabled tag pack '{packName}'.");
            };

            var infoStack = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center,
            };
            infoStack.Children.Add(new TextBlock
            {
                Text = packName,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            infoStack.Children.Add(new TextBlock
            {
                Text = summary,
                FontSize = 11,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var removeBtn = new Button
            {
                Content = "Remove",
                Height = 24,
                Padding = new Thickness(10, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            removeBtn.Classes.Add("compact");
            removeBtn.Click += (_, _) =>
            {
                if (TagPackOverlayStore.Shared.RemovePack(packId))
                    SetStatus($"Removed tag pack '{packName}'.");
            };

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 10,
            };
            rowGrid.Children.Add(toggle);
            Grid.SetColumn(infoStack, 1);
            rowGrid.Children.Add(infoStack);
            Grid.SetColumn(removeBtn, 2);
            rowGrid.Children.Add(removeBtn);

            var card = new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8),
                Child = rowGrid,
            };
            card.Bind(Border.BackgroundProperty, this.GetResourceObservable("RfBg"));
            card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("RfBorder"));

            PacksListPanel.Children.Add(card);
        }
    }

    private void RebuildVisibility()
    {
        _updatingUi = true;
        try
        {
            var settings = TagVisibilitySettings.Shared;
            ChkShowNames.IsChecked = settings.ShowCustomNames;
            ChkShowColors.IsChecked = settings.ShowColorTags;

            CategoriesWrap.Children.Clear();
            foreach (var (key, label) in TagVisibilitySettings.AllCategoryOptions)
            {
                var catKey = key;
                var cb = new CheckBox
                {
                    Content = label,
                    IsChecked = settings.IsCategoryEnabled(catKey),
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 14, 4),
                };
                cb.IsCheckedChanged += (_, _) =>
                {
                    if (!_updatingUi)
                        settings.SetCategoryEnabled(catKey, cb.IsChecked == true);
                };
                CategoriesWrap.Children.Add(cb);
            }
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void BeginKeyCapture(string slot, Button btn)
    {
        RefreshKeybindings();
        _capturingKeySlot = slot;
        btn.Content = "Press a key...";
    }

    private void OnPreferencesKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capturingPresetKey)
        {
            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                _capturingPresetKey = false;
                RefreshPresetKeyButtonText();
                return;
            }
            if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
                return;

            _capturedPresetKeybind = PresetStore.FormatKeybind(e.Key, e.KeyModifiers);
            _capturingPresetKey = false;
            RefreshPresetKeyButtonText();
            return;
        }

        if (_capturingKeySlot is null) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            _capturingKeySlot = null;
            RefreshKeybindings();
            return;
        }
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        var c = KeybindingsStore.Shared.Current;
        var keyName = e.Key.ToString();
        var updated = _capturingKeySlot switch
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
        _capturingKeySlot = null;
        KeybindingsStore.Shared.Update(updated);
        RefreshKeybindings();
        SetStatus($"Updated keybinding to {keyName}.");
    }

    private void RefreshKeybindings()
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

    private void RebuildPresetsPreview()
    {
        _updatingUi = true;
        try
        {
            var items = PresetStore.Shared.Presets.Select(p => new PresetListItem(p)).ToList();
            PresetList.ItemsSource = items;
            if (_editingPresetId is not null)
            {
                var match = items.FirstOrDefault(i => i.Preset.Id == _editingPresetId);
                if (match is not null)
                {
                    PresetList.SelectedItem = match;
                    PresetDeleteButton.IsEnabled = true;
                    return;
                }
            }
            if (items.Count > 0 && PresetList.SelectedItem is null)
            {
                PresetList.SelectedIndex = 0;
                LoadPresetIntoEditor(items[0].Preset);
            }
            else if (items.Count == 0)
            {
                StartNewPreset();
            }
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void StartNewPreset()
    {
        _capturingPresetKey = false;
        _editingPresetId = null;
        PresetList.SelectedItem = null;
        PresetNameBox.Text = string.Empty;
        PresetRenameBox.Text = string.Empty;
        PresetColorCombo.SelectedIndex = 0;
        _capturedPresetKeybind = null;
        RefreshPresetKeyButtonText();
        PresetErrorText.IsVisible = false;
        PresetDeleteButton.IsEnabled = false;
        PresetNameBox.Focus();
    }

    private void LoadPresetIntoEditor(TagPreset preset)
    {
        _capturingPresetKey = false;
        _editingPresetId = preset.Id;
        PresetNameBox.Text = preset.Name;
        PresetRenameBox.Text = preset.RenamePattern ?? string.Empty;
        _capturedPresetKeybind = preset.Keybind;
        RefreshPresetKeyButtonText();

        int colorIdx = _presetColorOptions.FindIndex(o => string.Equals(o.Value, preset.ColorHex, StringComparison.OrdinalIgnoreCase));
        PresetColorCombo.SelectedIndex = colorIdx >= 0 ? colorIdx : 0;
        PresetErrorText.IsVisible = false;
        PresetDeleteButton.IsEnabled = true;
    }

    private void RefreshPresetKeyButtonText()
    {
        PresetKeybindButton.Content = string.IsNullOrWhiteSpace(_capturedPresetKeybind)
            ? "None (click to set)"
            : _capturedPresetKeybind;
    }

    private void SaveCurrentPreset()
    {
        var name = PresetNameBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(name))
        {
            PresetErrorText.Text = "Please enter a preset name.";
            PresetErrorText.IsVisible = true;
            return;
        }

        var rename = string.IsNullOrWhiteSpace(PresetRenameBox.Text) ? null : PresetRenameBox.Text.Trim();
        var color = (PresetColorCombo.SelectedItem as PresetColorOption)?.Value;
        if (rename is null && color is null)
        {
            PresetErrorText.Text = "Choose a rename pattern, a color action, or both.";
            PresetErrorText.IsVisible = true;
            return;
        }

        var id = _editingPresetId ?? Guid.NewGuid().ToString("N")[..8];
        var preset = new TagPreset(id, name, rename, color, _capturedPresetKeybind);
        _editingPresetId = id;
        PresetErrorText.IsVisible = false;
        PresetStore.Shared.AddOrUpdate(preset);
        SetStatus($"Saved preset '{name}'.");
    }

    private void DeleteSelectedPreset()
    {
        if (PresetList.SelectedItem is not PresetListItem item) return;
        string name = item.Name;
        _editingPresetId = null;
        PresetStore.Shared.Delete(item.Preset.Id);
        SetStatus($"Deleted preset '{name}'.");
    }

    private void RefreshTools()
    {
        RadVideoPathText.Text = ToolPaths.FindRadVideo() ?? "Not configured (click Setup RAD Video Tools...)";
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Update)
            or nameof(MainViewModel.StagedUpdate)
            or nameof(MainViewModel.UpdateProgressText)
            or nameof(MainViewModel.CheckForUpdateMenuText)
            or nameof(MainViewModel.IsCheckingForUpdates))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAbout);
        }
    }

    private void RefreshAbout()
    {
        VersionText.Text = $"CrabForge {RageForge.Gui.Update.Updater.CurrentVersionDisplay}";
        if (_vm is null) return;

        UpdateStatusText.Text = _vm.UpdateStatusSummary;
        if (!string.IsNullOrWhiteSpace(_vm.CheckForUpdateMenuText))
            CheckUpdatesButton.Content = _vm.CheckForUpdateMenuText.Replace("_", string.Empty);
        CheckUpdatesButton.IsEnabled = _vm.CheckForUpdateManualCommand.CanExecute(null);

        bool hasUpdate = _vm.Update is not null;
        bool hasStaged = _vm.StagedUpdate is not null;

        DownloadUpdateButton.IsVisible = hasUpdate && !hasStaged;
        if (_vm.Update is { } u)
            DownloadUpdateButton.Content = $"1. Download {u.Tag}";

        OpenUpdateFolderButton.IsVisible = hasStaged;
        InstallUpdateButton.IsVisible = hasStaged;
        if (_vm.StagedUpdate is { } s)
            InstallUpdateButton.Content = $"2. Install {s.Info.Tag} & Restart";
    }
}
