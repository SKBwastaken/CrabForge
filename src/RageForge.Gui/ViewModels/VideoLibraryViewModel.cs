/* RAGEFORGE - Dedicated Video Library ViewModel */

using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Carve;
using RageForge.Core.Index;
using RageForge.Core.Video;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class VideoLibraryItem : ObservableObject
{
    private static readonly Regex ResRegex = new(@"(\d{3,4})x(\d{3,4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public IndexEntry Entry { get; }
    public RowItem Row { get; }
    public string Key { get; }
    public string Archive => Entry.Archive;
    public string OriginalName => Entry.Name;
    public ulong SizeBytes => Entry.Size;
    public string SizeText { get; }
    public int Width { get; }
    public int Height { get; }
    public string ResolutionText { get; }

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string? _customLabel;
    [ObservableProperty] private bool _hasCustomLabel;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty] private IBrush? _tagAccentBrush;
    [ObservableProperty] private bool _hasTagColor;
    [ObservableProperty] private bool _hasSpeech;
    [ObservableProperty] private string _speechBadge = string.Empty;
    [ObservableProperty] private string _categoryPrefix = string.Empty;
    [ObservableProperty] private double _durationSeconds;
    [ObservableProperty] private string _durationText = string.Empty;

    public string TranscriptSearchBlob { get; private set; } = string.Empty;

    public VideoLibraryItem(IndexEntry entry)
    {
        Entry = entry;
        Row = RowItem.ForEntry(entry);
        Key = FavoritesStore.KeyOf(entry);
        SizeText = RowItem.FormatSize(entry.Size);

        var m = ResRegex.Match(entry.Name);
        if (m.Success
            && int.TryParse(m.Groups[1].Value, out int w)
            && int.TryParse(m.Groups[2].Value, out int h))
        {
            Width = w;
            Height = h;
            ResolutionText = $"{w}x{h}";
        }
        else
        {
            ResolutionText = "Bink 2";
        }

        DisplayName = entry.Name;
    }

    public void RefreshMetadata(FavoritesStore store, TagVisibilitySettings visibility)
    {
        bool catEnabled = visibility.IsCategoryEnabled(AssetCategory.Video.ToString());
        bool showNames = visibility.ShowCustomNames && catEnabled;
        bool showColors = visibility.ShowColorTags && catEnabled;

        var fav = store.TryGet(Key);
        var rawLabel = fav?.Label ?? store.GetLabel(Key);
        var rawColor = store.GetColor(Key);

        IsFavorite = fav is not null;
        CustomLabel = showNames ? rawLabel : null;
        HasCustomLabel = !string.IsNullOrWhiteSpace(CustomLabel);
        DisplayName = HasCustomLabel ? CustomLabel! : OriginalName;

        Row.IsFavorite = IsFavorite;
        Row.FavoriteLabel = CustomLabel;
        Row.TagColor = showColors ? rawColor : null;
        HasTagColor = Row.HasTagColor;
        TagAccentBrush = Row.TagAccentBrush;

        CategoryPrefix = ExtractCategoryPrefix(rawLabel);

        VideoTranscriptEntry? transcript = TagPackOverlayStore.Shared.HasAnyTranscriptPack
            ? TagPackOverlayStore.Shared.GetTranscript(Entry.Offset)
            : VideoTranscriptStore.Shared.TryGetByOffset(Entry.Offset);

        if (transcript is { HasSpeech: true } t && !string.IsNullOrWhiteSpace(t.PrimaryEnglishText))
        {
            HasSpeech = true;
            string lang = t.DetectedLanguage.ToUpperInvariant();
            SpeechBadge = t.HasEnglishTranslation ? $"{lang}->EN" : lang;
            DurationSeconds = t.DurationSeconds;
            DurationText = t.DurationSeconds > 0 ? FormatDuration(t.DurationSeconds) : string.Empty;
            TranscriptSearchBlob = string.Join(" ",
                t.PrimaryEnglishText,
                t.Transcript,
                string.Join(" ", t.Keywords));
        }
        else
        {
            HasSpeech = false;
            SpeechBadge = string.Empty;
            DurationSeconds = transcript?.DurationSeconds ?? 0;
            DurationText = DurationSeconds > 0 ? FormatDuration(DurationSeconds) : string.Empty;
            TranscriptSearchBlob = string.Empty;
        }
    }

    private static string ExtractCategoryPrefix(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return string.Empty;
        int colon = label.IndexOf(':');
        if (colon is < 2 or > 16) return string.Empty;
        string prefix = label[..colon].Trim();
        return prefix.All(c => char.IsLetter(c) || c == ' ') ? prefix : string.Empty;
    }

    private static string FormatDuration(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }
}

public sealed record VideoFilterPill(string Key, string Label, int Count, bool IsActive);

public sealed partial class VideoLibraryViewModel : ViewModelBase
{
    private readonly Func<IReadOnlyList<IndexEntry>> _index;
    private readonly FavoritesStore _favorites;
    private readonly TagVisibilitySettings _visibility;

    private List<VideoLibraryItem> _all = [];
    private bool _loaded;

    public ObservableCollection<VideoLibraryItem> Items { get; } = [];
    public ObservableCollection<VideoFilterPill> FilterPills { get; } = [];

    [ObservableProperty] private VideoLibraryItem? _selectedItem;
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private string _activeFilterKey = "ALL";
    [ObservableProperty] private string _sortMode = "Name";
    [ObservableProperty] private string _summaryText = "No videos indexed yet.";

    public IReadOnlyList<string> SortModes { get; } = ["Name", "Size (Largest)", "Resolution", "Duration"];

    public VideoLibraryViewModel(
        Func<IReadOnlyList<IndexEntry>> index,
        FavoritesStore favorites,
        TagVisibilitySettings visibility)
    {
        _index = index;
        _favorites = favorites;
        _visibility = visibility;

        _favorites.Changed += OnTagsChanged;
        _visibility.Changed += OnTagsChanged;
        TagPackOverlayStore.Shared.Changed += OnTagsChanged;
    }

    public void Invalidate()
    {
        _loaded = false;
        _all.Clear();
        Items.Clear();
        FilterPills.Clear();
        SelectedItem = null;
        SummaryText = "No videos indexed yet.";
    }

    public void Activate()
    {
        if (!_loaded)
            RebuildAll();
    }

    private void OnTagsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_loaded) return;
        foreach (var item in _all)
            item.RefreshMetadata(_favorites, _visibility);
        RebuildPills();
        ApplyFilter();
    });

    partial void OnFilterTextChanged(string value) => ApplyFilter();
    partial void OnActiveFilterKeyChanged(string value)
    {
        RebuildPills();
        ApplyFilter();
    }
    partial void OnSortModeChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void SelectFilter(string key)
    {
        if (!string.IsNullOrWhiteSpace(key))
            ActiveFilterKey = key;
    }

    [RelayCommand]
    private void ClearFilter()
    {
        FilterText = string.Empty;
        ActiveFilterKey = "ALL";
    }

    private void RebuildAll()
    {
        _loaded = true;
        var entries = _index();
        _all = entries
            .Where(e => e.Kind == ResourceKind.Video)
            .Select(e =>
            {
                var item = new VideoLibraryItem(e);
                item.RefreshMetadata(_favorites, _visibility);
                return item;
            })
            .ToList();

        RebuildPills();
        ApplyFilter();
    }

    private void RebuildPills()
    {
        bool IsOn(string k) => ActiveFilterKey.Equals(k, StringComparison.OrdinalIgnoreCase);

        FilterPills.Clear();
        FilterPills.Add(new VideoFilterPill("ALL", "All", _all.Count, IsOn("ALL")));

        int spoken = _all.Count(x => x.HasSpeech);
        if (spoken > 0)
        {
            FilterPills.Add(new VideoFilterPill("SPEECH", "With Speech", spoken, IsOn("SPEECH")));
            FilterPills.Add(new VideoFilterPill("SILENT", "Silent / No Speech", _all.Count - spoken, IsOn("SILENT")));
        }

        var catCounts = _all
            .Where(x => x.CategoryPrefix.Length > 0)
            .GroupBy(x => x.CategoryPrefix, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(10);

        foreach (var g in catCounts)
        {
            string k = "CAT:" + g.Key;
            FilterPills.Add(new VideoFilterPill(k, g.Key, g.Count(), IsOn(k)));
        }

        if (!FilterPills.Any(p => p.Key.Equals(ActiveFilterKey, StringComparison.OrdinalIgnoreCase)))
            ActiveFilterKey = "ALL";
    }

    private void ApplyFilter()
    {
        string q = FilterText?.Trim() ?? string.Empty;
        IEnumerable<VideoLibraryItem> query = _all;

        if (ActiveFilterKey.Equals("SPEECH", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.HasSpeech);
        else if (ActiveFilterKey.Equals("SILENT", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => !x.HasSpeech);
        else if (ActiveFilterKey.StartsWith("CAT:", StringComparison.OrdinalIgnoreCase))
        {
            string cat = ActiveFilterKey[4..];
            query = query.Where(x => x.CategoryPrefix.Equals(cat, StringComparison.OrdinalIgnoreCase));
        }

        if (q.Length > 0)
        {
            query = query.Where(x =>
                x.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.OriginalName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.Archive.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.ResolutionText.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (x.TranscriptSearchBlob.Length > 0 && x.TranscriptSearchBlob.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        query = SortMode switch
        {
            "Size (Largest)" => query.OrderByDescending(x => x.SizeBytes).ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase),
            "Resolution" => query.OrderByDescending(x => (long)x.Width * x.Height).ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase),
            "Duration" => query.OrderByDescending(x => x.DurationSeconds).ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(x => x.HasCustomLabel ? 0 : 1).ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase),
        };

        var filtered = query.ToList();
        var prevKey = SelectedItem?.Key;

        Items.Clear();
        foreach (var item in filtered)
            Items.Add(item);

        if (prevKey is not null)
            SelectedItem = filtered.FirstOrDefault(x => x.Key == prevKey) ?? filtered.FirstOrDefault();
        else if (SelectedItem is null)
            SelectedItem = filtered.FirstOrDefault();

        int spokenShown = filtered.Count(x => x.HasSpeech);
        SummaryText = spokenShown > 0
            ? $"{filtered.Count:N0} of {_all.Count:N0} video(s) · {spokenShown:N0} with transcript"
            : $"{filtered.Count:N0} of {_all.Count:N0} video(s)";
    }
}
