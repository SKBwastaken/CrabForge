/* RAGEFORGE - Export / Import Tag Pack Dialog */

using Avalonia.Controls;
using RageForge.Gui.Models;

namespace RageForge.Gui.Views;

public sealed record TagPackCategoryOption(string? Key, string Label);

public sealed record TagPackExportOptions(
    bool IncludeLabels,
    bool IncludeColors,
    bool IncludeNotes,
    bool IncludePresets,
    string? CategoryKey,
    string CategoryLabel,
    bool IncludeTranscripts = false,
    bool IncludeRadio = false);

public sealed record TagPackImportOptions(
    bool OverwriteExisting,
    bool ImportLabels,
    bool ImportColors,
    bool ImportNotes,
    bool ImportPresets,
    bool LoadAsTogglePack = true,
    bool ImportTranscripts = true,
    bool ImportRadio = true);

public partial class TagPackDialog : Window
{
    public TagPackDialog()
    {
        InitializeComponent();
        CancelButton.Click += (_, _) => Close(null);
    }

    public static TagPackDialog ForExport(FavoritesStore store, PresetStore presets)
    {
        var dlg = new TagPackDialog
        {
            Title = "Export CrabForge Pack",
        };
        dlg.HeadlineText.Text = "Export Portable CrabForge Pack (.json)";
        dlg.SubtitleText.Text = "Exports only relative archive keys, custom names, colors, notes, presets, video transcripts, and radio metadata — no local paths or game files.";

        int labelsCount = store.GetAllLabelsSnapshot().Count;
        int colorsCount = store.GetAllColorsSnapshot().Count;
        int notesCount = store.GetAllNotesSnapshot().Count;
        int presetsCount = presets.Presets.Count;
        int transcriptsCount = TagPackService.GetLocalTranscriptsCount();
        var (hasRadio, radioSummary) = TagPackService.GetLocalRadioSummary();

        dlg.ChkLabels.Content = $"Custom Labels ({labelsCount:N0})";
        dlg.ChkColors.Content = $"Color Tags ({colorsCount:N0})";
        dlg.ChkNotes.Content = $"Folder Notes ({notesCount:N0})";
        dlg.ChkPresets.Content = $"Rename & Color Presets ({presetsCount:N0})";

        dlg.ChkTranscripts.IsVisible = transcriptsCount > 0;
        dlg.ChkTranscripts.Content = $"Video Transcripts ({transcriptsCount:N0})";
        dlg.ChkTranscripts.IsChecked = transcriptsCount > 0;

        dlg.ChkRadio.IsVisible = hasRadio;
        dlg.ChkRadio.Content = $"Radio Pack ({radioSummary})";
        dlg.ChkRadio.IsChecked = hasRadio;

        dlg.CategoryPanel.IsVisible = true;
        List<TagPackCategoryOption> cats =
        [
            new TagPackCategoryOption(null, "All Categories"),
            ..TagVisibilitySettings.AllCategoryOptions.Select(o => new TagPackCategoryOption(o.Key, o.Label)),
        ];
        dlg.CategoryCombo.ItemsSource = cats;
        dlg.CategoryCombo.SelectedIndex = 0;

        dlg.ConfirmButton.Content = "Choose File...";
        dlg.ConfirmButton.Click += (_, _) =>
        {
            var cat = dlg.CategoryCombo.SelectedItem as TagPackCategoryOption ?? cats[0];
            dlg.Close(new TagPackExportOptions(
                dlg.ChkLabels.IsChecked == true,
                dlg.ChkColors.IsChecked == true,
                dlg.ChkNotes.IsChecked == true,
                dlg.ChkPresets.IsChecked == true,
                cat.Key,
                cat.Label,
                dlg.ChkTranscripts.IsVisible && dlg.ChkTranscripts.IsChecked == true,
                dlg.ChkRadio.IsVisible && dlg.ChkRadio.IsChecked == true));
        };
        return dlg;
    }

    public static TagPackDialog ForImport(TagPack pack, string fileName)
    {
        var dlg = new TagPackDialog
        {
            Title = "Import CrabForge Pack",
        };
        dlg.HeadlineText.Text = "Import CrabForge Pack";
        dlg.SubtitleText.Text = $"Loaded '{fileName}'. Choose what to import and how conflicts are handled.";

        int l = pack.Labels?.Count ?? 0;
        int c = pack.Colors?.Count ?? 0;
        int n = pack.Notes?.Count ?? 0;
        int t = pack.Transcripts?.Count ?? 0;
        int p = pack.Presets?.Count ?? 0;
        var (hasRadio, radioSummary) = pack.Radio is { } radioEl
            ? TagPackService.DescribeRadioSection(radioEl)
            : (false, string.Empty);

        dlg.ChkLabels.Content = $"Custom Labels ({l:N0})";
        dlg.ChkLabels.IsEnabled = l > 0;
        dlg.ChkLabels.IsChecked = l > 0;

        dlg.ChkColors.Content = $"Color Tags ({c:N0})";
        dlg.ChkColors.IsEnabled = c > 0;
        dlg.ChkColors.IsChecked = c > 0;

        dlg.ChkNotes.Content = $"Notes ({n:N0})";
        dlg.ChkNotes.IsEnabled = n > 0;
        dlg.ChkNotes.IsChecked = n > 0;

        dlg.ChkTranscripts.IsVisible = t > 0;
        dlg.ChkTranscripts.Content = $"Video Transcripts ({t:N0})";
        dlg.ChkTranscripts.IsEnabled = t > 0;
        dlg.ChkTranscripts.IsChecked = t > 0;

        dlg.ChkRadio.IsVisible = hasRadio;
        dlg.ChkRadio.Content = $"Radio Pack ({radioSummary})";
        dlg.ChkRadio.IsEnabled = hasRadio;
        dlg.ChkRadio.IsChecked = hasRadio;

        dlg.ChkPresets.Content = $"Rename & Color Presets ({p:N0})";
        dlg.ChkPresets.IsEnabled = p > 0;
        dlg.ChkPresets.IsChecked = p > 0;

        bool hasTagOverlayContent = l > 0 || c > 0 || n > 0 || t > 0 || p > 0;
        dlg.MergePanel.IsVisible = hasTagOverlayContent;
        dlg.ChkLoadAsTogglePack.IsChecked = true;
        dlg.ConflictRadiosPanel.IsEnabled = false;
        dlg.ChkLoadAsTogglePack.IsCheckedChanged += (_, _) =>
            dlg.ConflictRadiosPanel.IsEnabled = dlg.ChkLoadAsTogglePack.IsChecked != true;

        dlg.ConfirmButton.Content = "Import";
        dlg.ConfirmButton.Click += (_, _) => dlg.Close(new TagPackImportOptions(
            dlg.RbOverwrite.IsChecked == true,
            dlg.ChkLabels.IsChecked == true,
            dlg.ChkColors.IsChecked == true,
            dlg.ChkNotes.IsChecked == true,
            dlg.ChkPresets.IsChecked == true,
            dlg.ChkLoadAsTogglePack.IsChecked == true,
            dlg.ChkTranscripts.IsVisible && dlg.ChkTranscripts.IsChecked == true,
            dlg.ChkRadio.IsVisible && dlg.ChkRadio.IsChecked == true));
        return dlg;
    }
}
