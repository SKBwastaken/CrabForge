/* RAGEFORGE - Standalone Audio Library View Model */

using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Audio;
using RageForge.Core.Index;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class AudioGroupNode : ObservableObject
{
    public AudioGroup? Group { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Glyph { get; init; }

    [ObservableProperty] private int _count;
}

public sealed partial class AudioRowItem : ObservableObject
{
    public required RowItem Row { get; init; }
    public required IndexEntry Entry { get; init; }
    public AudioEntryMeta Meta { get; set; }

    public string CatalogName { get; private set; } = string.Empty;
    public bool HasTranscript { get; private set; }
    public string TranscriptSearchText { get; private set; } = string.Empty;

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTagColor))]
    private IBrush _tagAccentBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _tagRowBrush = Brushes.Transparent;
    [ObservableProperty] private bool _hasCustomTag;

    public bool HasTagColor => !ReferenceEquals(TagAccentBrush, Brushes.Transparent);

    public string GroupLabel => Meta.StreamCount > 0 || Meta.Group != AudioGroup.Unknown
        ? AudioClassifier.Label(Meta.Group)
        : "Pending Scan";

    public string TracksText => Meta.StreamCount > 0 ? Meta.StreamCount.ToString("N0") : "—";

    public string DurationText
    {
        get
        {
            float sec = Meta.MaxTrackSeconds;
            if (sec <= 0f) return "—";
            if (sec < 10f) return $"{sec:0.0}s";
            var ts = TimeSpan.FromSeconds(sec);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
        }
    }

    public string FormatText
    {
        get
        {
            if (Meta.StreamCount == 0 && Meta.SampleRate == 0)
                return "AWC";
            var mode = Meta.Features.HasFlag(AwcFeatures.Multichannel) ? "Stream" : "Bank";
            var rate = Meta.SampleRate > 0 ? $" · {Meta.SampleRate / 1000}kHz" : string.Empty;
            var tag = Meta.Features.HasFlag(AwcFeatures.Granular) ? " · Granular"
                : Meta.Features.HasFlag(AwcFeatures.Markers) ? " · Markers"
                : string.Empty;
            return $"{mode}{rate}{tag}";
        }
    }

    public string SizeText => Row.SizeText;
    public string ArchiveText => Entry.Archive;
    public string OffsetText => Row.Offset;

    public void NotifyMetaChanged()
    {
        OnPropertyChanged(nameof(Meta));
        OnPropertyChanged(nameof(GroupLabel));
        OnPropertyChanged(nameof(TracksText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(FormatText));
    }

    public void RefreshCatalog(RadioCatalogData? catalog, RadioTranscriptStore transcripts)
    {
        CatalogName = catalog?.ResolveName(Entry.Archive, Entry.Offset) ?? string.Empty;
        var transcript = transcripts.TryGetByOffset(Entry.Offset);
        HasTranscript = transcript?.HasText == true;
        TranscriptSearchText = transcript?.SearchText ?? string.Empty;
    }

    public void SyncTags(FavoritesStore store, TagVisibilitySettings visibility)
    {
        var key = Row.FavoriteKey ?? FavoritesStore.KeyOf(Entry);
        bool catEnabled = visibility.IsCategoryEnabled(AssetCategory.Audio.ToString());
        bool showNames = visibility.ShowCustomNames && catEnabled;
        bool showColors = visibility.ShowColorTags && catEnabled;

        var fav = store.TryGet(key);
        var rawLabel = fav?.Label ?? store.GetLabel(key);
        var rawColor = store.GetColor(key);

        Row.IsFavorite = fav is not null;
        Row.FavoriteLabel = showNames ? rawLabel : null;
        Row.TagColor = showColors ? rawColor : null;

        DisplayName = ComposeDisplayName(rawLabel);
        IsFavorite = Row.IsFavorite;
        TagAccentBrush = Row.TagAccentBrush;
        TagRowBrush = Row.TagRowBrush;
        HasCustomTag = fav is not null || !string.IsNullOrWhiteSpace(rawLabel) || !string.IsNullOrWhiteSpace(rawColor);
    }

    private string ComposeDisplayName(string? rawLabel)
    {
        if (!string.IsNullOrWhiteSpace(rawLabel))
            return Row.DisplayName;
        if (CatalogName.Length > 0 && !CatalogName.Equals(Row.Name, StringComparison.Ordinal))
            return $"{CatalogName}  [{Row.Name}]";
        return Row.DisplayName;
    }
}

public sealed partial class AudioLibraryViewModel : ViewModelBase, IDisposable
{
    private static readonly AudioGroup[] GroupOrder =
    [
        AudioGroup.MusicAndStreams,
        AudioGroup.MultichannelStems,
        AudioGroup.EnginesAndGranular,
        AudioGroup.DialogueAndVoice,
        AudioGroup.LargeSfxBanks,
        AudioGroup.SmallSfxBanks,
        AudioGroup.SingleShortSounds,
        AudioGroup.Unknown,
    ];

    private readonly FavoritesStore _favorites;
    private readonly Func<string> _gameRoot;
    private readonly Func<IReadOnlyList<IndexEntry>> _index;
    private readonly Action<string> _status;

    private Dictionary<string, AudioEntryMeta> _metaCache = new(StringComparer.Ordinal);
    private List<AudioRowItem> _allAudio = [];
    private RadioCatalogData? _catalog;
    private RadioTranscriptStore _transcripts = RadioTranscriptStore.Empty;
    private int _loadedEntryCount = -1;
    private string _loadedRoot = string.Empty;
    private bool _metaLoaded;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _filterCts;
    private bool _disposed;

    private readonly List<AudioGroupNode> _allGroups = [];

    public AudioLibraryViewModel(
        FavoritesStore favorites,
        Func<string> gameRoot,
        Func<IReadOnlyList<IndexEntry>> index,
        Action<string> status)
    {
        _favorites = favorites;
        _gameRoot = gameRoot;
        _index = index;
        _status = status;
        _catalog = RadioCatalogStore.Get();
        _transcripts = RadioTranscriptStore.Shared;
        RadioCatalogStore.Changed += OnCatalogChanged;
        RadioTranscriptStore.Changed += OnTranscriptsChanged;

        _allGroups.Add(new AudioGroupNode
        {
            Group = null,
            Name = "All Audio",
            Description = "Every indexed .awc audio file",
            Glyph = "\uE8D6",
        });
        foreach (var g in GroupOrder)
        {
            _allGroups.Add(new AudioGroupNode
            {
                Group = g,
                Name = AudioClassifier.Label(g),
                Description = AudioClassifier.Description(g),
                Glyph = AudioClassifier.Glyph(g),
            });
        }
        foreach (var node in _allGroups)
            Groups.Add(node);
        _selectedGroup = Groups[0];
    }

    public ObservableCollection<AudioGroupNode> Groups { get; } = [];
    [ObservableProperty] private AudioGroupNode? _selectedGroup;

    [ObservableProperty] private ObservableCollection<AudioRowItem> _items = [];
    [ObservableProperty] private AudioRowItem? _selectedItem;

    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private bool _onlyUntagged;
    [ObservableProperty] private bool _onlyStreams;
    [ObservableProperty] private bool _onlyWithTranscript;
    [ObservableProperty] private string _sortBy = "Name";
    [ObservableProperty] private bool _sortDescending;

    public string NameHeader => FormatHeader("Name", "Name");
    public string GroupHeader => FormatHeader("Group", "Group");
    public string TracksHeader => FormatHeader("Tracks", "Tracks");
    public string LengthHeader => FormatHeader("Length", "Length");
    public string FormatHeaderText => FormatHeader("Format", "Format");
    public string SizeHeader => FormatHeader("Size", "Size");
    public string ArchiveHeader => FormatHeader("Archive", "Archive");

    private string FormatHeader(string label, string key)
    {
        if (!string.Equals(SortBy, key, StringComparison.Ordinal))
            return label;
        return SortDescending ? $"{label} ▼" : $"{label} ▲";
    }

    private void NotifySortHeaders()
    {
        OnPropertyChanged(nameof(NameHeader));
        OnPropertyChanged(nameof(GroupHeader));
        OnPropertyChanged(nameof(TracksHeader));
        OnPropertyChanged(nameof(LengthHeader));
        OnPropertyChanged(nameof(FormatHeaderText));
        OnPropertyChanged(nameof(SizeHeader));
        OnPropertyChanged(nameof(ArchiveHeader));
    }

    private bool _suppressSortRefresh;

    [RelayCommand]
    public void SortByColumn(string column)
    {
        if (string.Equals(SortBy, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            _suppressSortRefresh = true;
            try
            {
                SortDescending = column is "Tracks" or "Length" or "Size";
                SortBy = column;
            }
            finally
            {
                _suppressSortRefresh = false;
            }
            NotifySortHeaders();
            ApplyFilter();
        }
    }

    public bool HasTranscripts => _transcripts.SpeechCount > 0;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private double _scanProgress;
    [ObservableProperty] private string _scanStatus = string.Empty;
    [ObservableProperty] private string _listInfo = "Open the Audio tab after indexing to browse grouped audio.";

    partial void OnSelectedGroupChanged(AudioGroupNode? value) => ApplyFilter();
    partial void OnOnlyUntaggedChanged(bool value) => ApplyFilter();
    partial void OnOnlyStreamsChanged(bool value) => ApplyFilter();
    partial void OnOnlyWithTranscriptChanged(bool value) => ApplyFilter();
    partial void OnSortByChanged(string value)
    {
        if (_suppressSortRefresh) return;
        NotifySortHeaders();
        ApplyFilter();
    }
    partial void OnSortDescendingChanged(bool value)
    {
        if (_suppressSortRefresh) return;
        NotifySortHeaders();
        ApplyFilter();
    }

    partial void OnSearchChanged(string value)
    {
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        var cts = _filterCts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Delay(120, token).ContinueWith(
            _ => Avalonia.Threading.Dispatcher.UIThread.Post(ApplyFilter),
            token,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }

    public void Activate()
    {
        var allEntries = _index();
        var root = _gameRoot();
        if (allEntries.Count == 0)
        {
            _allAudio.Clear();
            UpdateGroupCounts();
            Items = [];
            ListInfo = "No indexed entries loaded yet.";
            return;
        }

        if (!_metaLoaded)
        {
            _metaCache = AudioMetaCache.Load();
            _metaLoaded = true;
        }

        if (_loadedEntryCount != allEntries.Count || !string.Equals(_loadedRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            BuildAllItems(allEntries);
            _loadedEntryCount = allEntries.Count;
            _loadedRoot = root;
            UpdateGroupCounts();
            ApplyFilter();
        }

        if (!IsScanning && CountUncached() > 0)
            _ = ScanMissingAsync(force: false);
    }

    [RelayCommand]
    private void Rescan()
    {
        if (IsScanning) return;
        _ = ScanMissingAsync(force: true);
    }

    [RelayCommand]
    private void CancelScan()
    {
        _scanCts?.Cancel();
    }

    private void BuildAllItems(IReadOnlyList<IndexEntry> allEntries)
    {
        var vis = TagVisibilitySettings.Shared;
        var list = new List<AudioRowItem>();
        foreach (var e in allEntries)
        {
            if (e.Category != AssetCategory.Audio)
                continue;

            var row = RowItem.ForEntry(e);
            var key = row.FavoriteKey!;
            var meta = _metaCache.TryGetValue(key, out var cached) && cached.Size == e.Size
                ? cached
                : new AudioEntryMeta(e.Size, AudioGroup.Unknown, 0, 0, 0, 0, 0, AwcFeatures.None);

            var item = new AudioRowItem
            {
                Row = row,
                Entry = e,
                Meta = meta,
            };
            item.RefreshCatalog(_catalog, _transcripts);
            item.SyncTags(_favorites, vis);
            list.Add(item);
        }
        _allAudio = list;
    }

    private void OnCatalogChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _catalog = RadioCatalogStore.Get();
        RefreshCatalogData();
    });

    private void OnTranscriptsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _transcripts = RadioTranscriptStore.Shared;
        RefreshCatalogData();
    });

    private void RefreshCatalogData()
    {
        var vis = TagVisibilitySettings.Shared;
        foreach (var item in _allAudio)
        {
            item.RefreshCatalog(_catalog, _transcripts);
            item.SyncTags(_favorites, vis);
        }

        OnPropertyChanged(nameof(HasTranscripts));
        if (!HasTranscripts && OnlyWithTranscript)
        {
            OnlyWithTranscript = false;
            return;
        }
        if (_allAudio.Count == 0)
            return;
        ApplyFilter();
    }

    private int CountUncached()
    {
        int missing = 0;
        foreach (var item in _allAudio)
        {
            var key = item.Row.FavoriteKey!;
            if (!_metaCache.TryGetValue(key, out var cached) || cached.Size != item.Entry.Size)
                missing++;
        }
        return missing;
    }

    private async Task ScanMissingAsync(bool force)
    {
        var root = _gameRoot();
        if (string.IsNullOrWhiteSpace(root) || _allAudio.Count == 0)
            return;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = _scanCts = new CancellationTokenSource();
        var ct = cts.Token;

        if (force)
        {
            foreach (var item in _allAudio)
                _metaCache.Remove(item.Row.FavoriteKey!);
        }

        var entries = _allAudio.Select(a => a.Entry).ToList();
        IsScanning = true;
        ScanProgress = 0;
        ScanStatus = $"Scanning headers for {entries.Count:N0} audio files...";
        _status(ScanStatus);

        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (_disposed || ct.IsCancellationRequested) return;
            ScanProgress = p.Total > 0 ? 100.0 * p.Done / p.Total : 100.0;
            ScanStatus = $"Analyzing AWC headers: {p.Done:N0} / {p.Total:N0}";
        });

        try
        {
            int scanned = await AudioMetaCache.ScanMissingAsync(root, entries, _metaCache, progress, ct);
            if (_disposed || ct.IsCancellationRequested) return;

            foreach (var item in _allAudio)
            {
                var key = item.Row.FavoriteKey!;
                if (_metaCache.TryGetValue(key, out var meta))
                {
                    item.Meta = meta;
                    item.NotifyMetaChanged();
                }
            }

            UpdateGroupCounts();
            ApplyFilter();
            ScanStatus = $"Classified {scanned:N0} audio headers.";
            _status(ScanStatus);
        }
        catch (OperationCanceledException)
        {
            ScanStatus = "Audio header scan cancelled.";
            _status(ScanStatus);
        }
        catch (Exception ex)
        {
            ScanStatus = $"Audio header scan failed: {ex.Message}";
            _status(ScanStatus);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void UpdateGroupCounts()
    {
        var counts = new int[Enum.GetValues<AudioGroup>().Length];
        foreach (var item in _allAudio)
        {
            int idx = (int)item.Meta.Group;
            if ((uint)idx < (uint)counts.Length)
                counts[idx]++;
        }

        _allGroups[0].Count = _allAudio.Count;
        for (int i = 1; i < _allGroups.Count; i++)
        {
            if (_allGroups[i].Group is { } g)
                _allGroups[i].Count = counts[(int)g];
        }

        var prev = SelectedGroup;
        Groups.Clear();
        Groups.Add(_allGroups[0]);
        for (int i = 1; i < _allGroups.Count; i++)
        {
            if (_allGroups[i].Count > 0)
                Groups.Add(_allGroups[i]);
        }
        SelectedGroup = prev is not null && Groups.Contains(prev) ? prev : Groups[0];
    }

    public void RefreshTagsInPlace()
    {
        if (_allAudio.Count == 0)
            return;

        var vis = TagVisibilitySettings.Shared;
        foreach (var item in _allAudio)
            item.SyncTags(_favorites, vis);

        if (OnlyUntagged)
            ApplyFilter();
    }

    public void ApplyFilter()
    {
        if (_allAudio.Count == 0)
        {
            Items = [];
            ListInfo = "0 items";
            return;
        }

        var selectedGroup = SelectedGroup?.Group;
        var needle = Search.Trim();
        bool hasSearch = needle.Length > 0;
        bool onlyUntagged = OnlyUntagged;
        bool onlyStreams = OnlyStreams;
        bool onlyWithTranscript = OnlyWithTranscript;

        var filtered = new List<AudioRowItem>();
        foreach (var item in _allAudio)
        {
            if (selectedGroup is { } g && item.Meta.Group != g)
                continue;
            if (onlyUntagged && item.HasCustomTag)
                continue;
            if (onlyStreams && !item.Meta.Features.HasFlag(AwcFeatures.Multichannel))
                continue;
            if (onlyWithTranscript && !item.HasTranscript)
                continue;
            if (hasSearch
                && !item.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !item.Entry.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !item.ArchiveText.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !item.OffsetText.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !item.GroupLabel.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !item.TranscriptSearchText.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            filtered.Add(item);
        }

        Comparison<AudioRowItem> cmp = SortBy switch
        {
            "Group" => (a, b) =>
            {
                int c = string.Compare(a.GroupLabel, b.GroupLabel, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            },
            "Tracks" => (a, b) =>
            {
                int c = a.Meta.StreamCount.CompareTo(b.Meta.StreamCount);
                return c != 0 ? c : a.Entry.Size.CompareTo(b.Entry.Size);
            },
            "Length" => (a, b) =>
            {
                int c = a.Meta.MaxTrackSeconds.CompareTo(b.Meta.MaxTrackSeconds);
                return c != 0 ? c : a.Entry.Size.CompareTo(b.Entry.Size);
            },
            "Format" => (a, b) =>
            {
                int c = string.Compare(a.FormatText, b.FormatText, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            },
            "Size" => (a, b) => a.Entry.Size.CompareTo(b.Entry.Size),
            "Archive" => (a, b) =>
            {
                int c = string.Compare(a.Entry.Archive, b.Entry.Archive, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Entry.Offset.CompareTo(b.Entry.Offset);
            },
            _ => (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase),
        };
        if (SortDescending)
            filtered.Sort((a, b) => -cmp(a, b));
        else
            filtered.Sort(cmp);

        var prev = SelectedItem;
        Items = new ObservableCollection<AudioRowItem>(filtered);
        if (prev is not null && filtered.Contains(prev))
            SelectedItem = prev;

        ListInfo = filtered.Count == _allAudio.Count
            ? $"{filtered.Count:N0} audio entries"
            : $"{filtered.Count:N0} of {_allAudio.Count:N0} audio entries";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RadioCatalogStore.Changed -= OnCatalogChanged;
        RadioTranscriptStore.Changed -= OnTranscriptsChanged;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _filterCts?.Cancel();
        _filterCts?.Dispose();
    }
}
