/* RAGEFORGE - Textures Browser View Model */

using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Carve;
using RageForge.Core.Imaging;
using RageForge.Core.Index;
using RageForge.Core.Model;
using RageForge.Core.Ttpf;
using RageForge.Gui.Imaging;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public enum TextureGroupKind
{
    All,
    TtpfAll,
    Dictionaries,
    PngImages,
    Store,
}

public sealed partial class TextureGroupNode : ObservableObject
{
    public required TextureGroupKind Kind { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Glyph { get; init; }
    public TtpfStore? Store { get; init; }

    [ObservableProperty] private int _count;
}

public sealed partial class TexturesViewModel : ViewModelBase, IDisposable
{
    private const int MaxListed = 50000;

    private readonly Func<string> _folderPath;
    private readonly Func<IReadOnlyList<IndexEntry>> _index;
    private readonly Func<IReadOnlyList<TtpfStore>> _stores;
    private readonly Func<RowItem, RowItem> _annotate;
    private readonly Action<string> _status;

    private List<RowItem> _all = [];
    private readonly List<TextureGroupNode> _allGroups = [];
    private List<TextureGroupNode> _allStoreNodes = [];
    private IReadOnlyList<IndexEntry>? _builtEntries;
    private int _builtEntryCount = -1;
    private IReadOnlyList<TtpfStore>? _builtStores;
    private int _builtStoreCount = -1;
    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _decodeCts;
    private int _buildVersion;
    private int _filterVersion;
    private bool _suppressSelectionSwitch;
    private bool _suppressChannelRebuild;
    private bool _disposed;
    private ulong? _pendingSelectHash;

    private DecodedTexture? _decodedTexture;
    private byte[]? _rawRgba;
    private int _rawW;
    private int _rawH;
    private byte[]? _rawPngBytes;

    public TexturesViewModel(
        Func<string> folderPath,
        Func<IReadOnlyList<IndexEntry>> index,
        Func<IReadOnlyList<TtpfStore>> stores,
        Func<RowItem, RowItem> annotate,
        Action<string> status)
    {
        _folderPath = folderPath;
        _index = index;
        _stores = stores;
        _annotate = annotate;
        _status = status;

        _allGroups.Add(new TextureGroupNode
        {
            Kind = TextureGroupKind.All,
            Name = "All Textures",
            Description = "Every .ttpf texture, #td texture dictionary, and PNG image",
            Glyph = "\uEB9F",
        });
        _allGroups.Add(new TextureGroupNode
        {
            Kind = TextureGroupKind.TtpfAll,
            Name = ".ttpf Textures",
            Description = "Streamed textures stored in .ttpf archives",
            Glyph = "\uE91B",
        });
        _allGroups.Add(new TextureGroupNode
        {
            Kind = TextureGroupKind.Dictionaries,
            Name = "#td Dictionaries",
            Description = "Embedded texture dictionaries inside RPF archives",
            Glyph = "\uE8B7",
        });
        _allGroups.Add(new TextureGroupNode
        {
            Kind = TextureGroupKind.PngImages,
            Name = "PNG Images",
            Description = "Standalone PNG image assets",
            Glyph = "\uE91B",
        });

        foreach (var g in _allGroups)
            Groups.Add(g);
        _selectedGroup = Groups[0];
    }

    public IReadOnlyList<string> SortOptions { get; } =
    [
        "Name",
        "Type / Format",
        "Size (Largest)",
        "Location",
    ];

    public ObservableCollection<TextureGroupNode> Groups { get; } = [];
    public ObservableCollection<TextureGroupNode> StoreNodes { get; } = [];
    public ObservableCollection<DictTexture> DictTextures { get; } = [];
    public ObservableCollection<ExtensionFilterChip> FilterChips { get; } = [];

    [ObservableProperty] private bool _hasFilterChips;
    [ObservableProperty] private bool _hasOverflowChips;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterChipsMaxHeight), nameof(FilterChipsToggleText))]
    private bool _filterChipsExpanded;
    [ObservableProperty] private TextureGroupNode? _selectedGroup;

    public double FilterChipsMaxHeight => FilterChipsExpanded ? 240 : 28;
    public string FilterChipsToggleText => FilterChipsExpanded ? "Less ▴" : "More ▾";
    [ObservableProperty] private TextureGroupNode? _selectedStore;
    [ObservableProperty] private string _storeSearch = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStores))]
    private int _storeCount;

    [ObservableProperty] private ObservableCollection<RowItem> _items = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanRevealInArchive), nameof(SelectedFavoriteGlyph), nameof(SelectedFavoriteTip))]
    private RowItem? _selectedItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private string _search = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameHeader), nameof(FormatHeader), nameof(SizeHeader), nameof(LocationHeader))]
    private string _sortBy = "Name";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameHeader), nameof(FormatHeader), nameof(SizeHeader), nameof(LocationHeader))]
    private bool _sortDescending;
    [ObservableProperty] private bool _isEmptyState;
    [ObservableProperty] private string _listInfo = "Open the Textures tab after indexing to browse textures.";

    private string _selectedFilterKey = string.Empty;

    public bool HasStores => StoreCount > 0;
    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(Search) || _selectedFilterKey.Length > 0;
    public bool HasActiveFilterChip => _selectedFilterKey.Length > 0;
    public string ActiveFilterBadge => _selectedFilterKey.Length > 0 ? $"Filter: {_selectedFilterKey}" : string.Empty;
    public string SearchPlaceholder => _selectedFilterKey.Length > 0
        ? $"Filter {_selectedFilterKey} textures..."
        : "Filter textures by name, hash, format, resolution, or store...";
    public string SelectedFavoriteGlyph => SelectedItem?.IsFavorite == true ? "\uE735" : "\uE734";
    public string SelectedFavoriteTip => SelectedItem?.IsFavorite == true ? "Edit or remove favorite" : "Add to Favorites";

    public string NameHeader => FormatHeaderText("Name", "Name");
    public string FormatHeader => FormatHeaderText("Format / Size", "Type / Format");
    public string SizeHeader => FormatHeaderText("Bytes", "Size (Largest)", naturalDescending: true);
    public string LocationHeader => FormatHeaderText("Store / Archive", "Location");

    private string FormatHeaderText(string label, string key, bool naturalDescending = false)
    {
        if (!string.Equals(SortBy, key, StringComparison.Ordinal))
            return label;
        bool desc = naturalDescending ? !SortDescending : SortDescending;
        return desc ? $"{label} ▼" : $"{label} ▲";
    }

    [ObservableProperty] private Bitmap? _previewImage;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewZoomed), nameof(PreviewZoomText))]
    private double? _previewZoom;
    [ObservableProperty] private bool _isPreviewLoading;

    public bool IsPreviewZoomed => PreviewZoom is not null;
    public string PreviewZoomText => PreviewZoom is { } z ? $"{Math.Round(z * 100):0}%" : "Fit";

    [RelayCommand]
    public void ResetPreviewZoom() => PreviewZoom = null;
    [ObservableProperty] private string _previewTitle = "No texture selected";
    [ObservableProperty] private string _previewSubtitle = "Select a texture or #td dictionary to preview it.";
    [ObservableProperty] private string _previewMeta = string.Empty;
    [ObservableProperty] private string _previewError = string.Empty;
    [ObservableProperty] private bool _hasPreviewError;
    [ObservableProperty] private DictTexture? _selectedDictTexture;
    [ObservableProperty] private bool _hasDictionary;
    [ObservableProperty] private bool _canExportPng;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelR = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelG = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelB = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private bool _channelA = true;

    public bool HasSelection => SelectedItem is not null;
    public bool CanRevealInArchive => SelectedItem?.Entry is not null;
    public bool HasChannelFilter => !ChannelR || !ChannelG || !ChannelB || !ChannelA;
    public bool CanFilterChannels => _rawRgba is not null;

    partial void OnPreviewImageChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        oldValue?.Dispose();
        if (_disposed)
            newValue?.Dispose();
    }

    partial void OnSelectedGroupChanged(TextureGroupNode? value)
    {
        if (_suppressSelectionSwitch) return;
        if (value is not null && SelectedStore is not null)
        {
            _suppressSelectionSwitch = true;
            SelectedStore = null;
            _suppressSelectionSwitch = false;
        }
        _selectedFilterKey = string.Empty;
        _ = ApplyFilterAsync(rebuildChips: true);
    }

    partial void OnSelectedStoreChanged(TextureGroupNode? value)
    {
        if (_suppressSelectionSwitch) return;
        if (value is not null && SelectedGroup is not null)
        {
            _suppressSelectionSwitch = true;
            SelectedGroup = null;
            _suppressSelectionSwitch = false;
        }
        else if (value is null && SelectedGroup is null && Groups.Count > 0)
        {
            _suppressSelectionSwitch = true;
            SelectedGroup = Groups[0];
            _suppressSelectionSwitch = false;
        }
        _selectedFilterKey = string.Empty;
        _ = ApplyFilterAsync(rebuildChips: true);
    }

    partial void OnStoreSearchChanged(string value) => ApplyStoreFilter();
    partial void OnSortByChanged(string value) => _ = ApplyFilterAsync(rebuildChips: false);
    partial void OnSortDescendingChanged(bool value) => _ = ApplyFilterAsync(rebuildChips: false);

    private void NotifyFilterChipState()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(HasActiveFilterChip));
        OnPropertyChanged(nameof(ActiveFilterBadge));
        OnPropertyChanged(nameof(SearchPlaceholder));
    }

    [RelayCommand]
    private void SelectFilterChip(string? key)
    {
        _selectedFilterKey = key ?? string.Empty;
        foreach (var chip in FilterChips)
            chip.IsSelected = chip.Key == _selectedFilterKey;
        NotifyFilterChipState();
        _ = ApplyFilterAsync(rebuildChips: false);
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _selectedFilterKey = string.Empty;
        foreach (var chip in FilterChips)
            chip.IsSelected = chip.Key.Length == 0;
        if (!string.IsNullOrEmpty(Search))
            Search = string.Empty;
        NotifyFilterChipState();
        _ = ApplyFilterAsync(rebuildChips: false);
    }

    [RelayCommand]
    public void SortByColumn(string column)
    {
        if (string.Equals(SortBy, column, StringComparison.Ordinal))
            SortDescending = !SortDescending;
        else
        {
            SortDescending = false;
            SortBy = column;
        }
    }

    partial void OnSearchChanged(string value)
    {
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        var cts = _filterCts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Delay(120, token).ContinueWith(
            _ => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ApplyFilterAsync(rebuildChips: false)),
            token,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }

    partial void OnSelectedItemChanged(RowItem? value) => _ = LoadPreviewAsync(value);
    partial void OnSelectedDictTextureChanged(DictTexture? value) => _ = DecodeDictTextureAsync(value);

    partial void OnChannelRChanged(bool value) => RebuildChannelImage();
    partial void OnChannelGChanged(bool value) => RebuildChannelImage();
    partial void OnChannelBChanged(bool value) => RebuildChannelImage();
    partial void OnChannelAChanged(bool value) => RebuildChannelImage();

    [RelayCommand]
    private void ResetChannels()
    {
        ResetChannelFlags();
        RebuildChannelImage();
    }

    public void Invalidate()
    {
        _builtEntries = null;
        _builtEntryCount = -1;
        _builtStores = null;
        _builtStoreCount = -1;
    }

    public void FocusTextureHash(ulong hash)
    {
        _pendingSelectHash = hash;
        _selectedFilterKey = string.Empty;
        _suppressSelectionSwitch = true;
        SelectedStore = null;
        SelectedGroup = Groups[0];
        _suppressSelectionSwitch = false;
        Search = hash.ToString("x16");
        if (_all.Count > 0)
            _ = ApplyFilterAsync(rebuildChips: true);
    }

    public void Activate()
    {
        var entries = _index();
        var stores = _stores();
        if (ReferenceEquals(_builtEntries, entries) && _builtEntryCount == entries.Count
            && ReferenceEquals(_builtStores, stores) && _builtStoreCount == stores.Count)
        {
            return;
        }

        _builtEntries = entries;
        _builtEntryCount = entries.Count;
        _builtStores = stores;
        _builtStoreCount = stores.Count;

        int version = Interlocked.Increment(ref _buildVersion);
        string root = _folderPath();
        ListInfo = "Loading textures...";

        _ = Task.Run(() => BuildAll(entries, stores, root)).ContinueWith(t =>
        {
            if (_disposed || version != _buildVersion || t.IsFaulted || t.IsCanceled) return;
            var result = t.Result;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || version != _buildVersion) return;
                _all = result.Rows;
                _allGroups[0].Count = result.Rows.Count;
                _allGroups[1].Count = result.TtpfCount;
                _allGroups[2].Count = result.DictCount;
                _allGroups[3].Count = result.PngCount;

                var prevGroup = SelectedGroup;
                _suppressSelectionSwitch = true;
                Groups.Clear();
                Groups.Add(_allGroups[0]);
                for (int i = 1; i < _allGroups.Count; i++)
                {
                    if (_allGroups[i].Count > 0)
                        Groups.Add(_allGroups[i]);
                }
                if (SelectedStore is null)
                    SelectedGroup = prevGroup is not null && Groups.Contains(prevGroup) ? prevGroup : Groups[0];
                _suppressSelectionSwitch = false;

                _allStoreNodes = result.StoreNodes;
                StoreCount = _allStoreNodes.Count;
                ApplyStoreFilter();
                _ = ApplyFilterAsync(rebuildChips: true);
            });
        }, TaskScheduler.Default);
    }

    public void RefreshAnnotations()
    {
        if (_all.Count == 0) return;
        foreach (var row in _all)
            _annotate(row);
        if (SelectedItem is { } sel)
            PreviewTitle = sel.DisplayName;
        OnPropertyChanged(nameof(SelectedFavoriteGlyph));
        OnPropertyChanged(nameof(SelectedFavoriteTip));
        _ = ApplyFilterAsync(rebuildChips: false);
    }

    private sealed record BuildResult(
        List<RowItem> Rows,
        List<TextureGroupNode> StoreNodes,
        int TtpfCount,
        int DictCount,
        int PngCount);

    private BuildResult BuildAll(IReadOnlyList<IndexEntry> entries, IReadOnlyList<TtpfStore> stores, string gameRoot)
    {
        int totalTtpf = 0;
        var storeNodes = new List<TextureGroupNode>(stores.Count);
        foreach (var s in stores.OrderBy(x => Path.GetFileName(x.Path), StringComparer.OrdinalIgnoreCase))
        {
            totalTtpf += s.Textures.Count;
            storeNodes.Add(new TextureGroupNode
            {
                Kind = TextureGroupKind.Store,
                Name = Path.GetFileName(s.Path),
                Description = s.Path,
                Glyph = "\uEB9F",
                Store = s,
                Count = s.Textures.Count,
            });
        }

        var rows = new List<RowItem>(totalTtpf + 1024);
        foreach (var store in stores)
        {
            foreach (var tex in store.Textures)
                rows.Add(_annotate(RowItem.ForTexture(store, tex, gameRoot)));
        }

        int dictCount = 0;
        int pngCount = 0;
        foreach (var e in entries)
        {
            if (e.Tag == "td")
            {
                rows.Add(_annotate(RowItem.ForEntry(e)));
                dictCount++;
            }
            else if (e.Kind == ResourceKind.Png)
            {
                rows.Add(_annotate(RowItem.ForEntry(e)));
                pngCount++;
            }
        }

        return new BuildResult(rows, storeNodes, totalTtpf, dictCount, pngCount);
    }

    private void ApplyStoreFilter()
    {
        string needle = StoreSearch.Trim();
        var prev = SelectedStore;
        StoreNodes.Clear();
        foreach (var node in _allStoreNodes)
        {
            if (needle.Length == 0 || node.Name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                StoreNodes.Add(node);
        }
        if (prev is not null && StoreNodes.Contains(prev))
        {
            _suppressSelectionSwitch = true;
            SelectedStore = prev;
            _suppressSelectionSwitch = false;
        }
    }

    private async Task ApplyFilterAsync(bool rebuildChips = false)
    {
        var snapshot = _all;
        if (snapshot.Count == 0)
        {
            Items = [];
            SelectedItem = null;
            FilterChips.Clear();
            HasFilterChips = false;
            ListInfo = "No indexed textures found.";
            return;
        }

        int version = Interlocked.Increment(ref _filterVersion);
        var activeNode = SelectedStore ?? SelectedGroup;
        var kind = activeNode?.Kind ?? TextureGroupKind.All;
        var storeFilter = activeNode?.Store;
        var needle = Search.Trim();
        var sortBy = SortBy;
        var desc = SortDescending;
        var filterKey = _selectedFilterKey;

        var (list, totalMatched, chips) = await Task.Run(() => FilterAndSort(snapshot, kind, storeFilter, filterKey, needle, sortBy, desc, rebuildChips));
        if (_disposed || version != _filterVersion) return;

        if (rebuildChips && chips is not null)
        {
            FilterChips.Clear();
            foreach (var c in chips)
            {
                c.IsSelected = c.Key == _selectedFilterKey;
                FilterChips.Add(c);
            }
            HasFilterChips = FilterChips.Count > 2;
            HasOverflowChips = FilterChips.Count > 5;
            if (!HasOverflowChips) FilterChipsExpanded = false;
        }

        var previous = SelectedItem;
        Items = new ObservableCollection<RowItem>(list);
        if (_pendingSelectHash is { } pendingHash)
        {
            var match = list.FirstOrDefault(r => r.Texture?.Hash == pendingHash);
            if (match is not null)
            {
                _pendingSelectHash = null;
                SelectedItem = match;
            }
            else
            {
                SelectedItem = previous is not null && list.Contains(previous) ? previous : null;
            }
        }
        else
        {
            SelectedItem = previous is not null && list.Contains(previous) ? previous : null;
        }
        ListInfo = totalMatched > list.Count
            ? $"{list.Count:N0} of {totalMatched:N0} texture(s) — filter to narrow"
            : $"{list.Count:N0} texture(s)";
        IsEmptyState = list.Count == 0 && snapshot.Count > 0;
        NotifyFilterChipState();
        if (totalMatched > 0)
            _status($"Textures: {totalMatched:N0} item(s)");
    }

    private static string TextureChipKey(RowItem r)
    {
        if (r.Texture is { } t) return t.FormatName;
        if (r.Entry?.Tag == "td") return "#td";
        if (r.Entry?.Kind == ResourceKind.Png) return "PNG";
        return r.Type;
    }

    private static (List<RowItem> Shown, int Total, List<ExtensionFilterChip>? Chips) FilterAndSort(
        List<RowItem> source,
        TextureGroupKind kind,
        TtpfStore? storeFilter,
        string filterKey,
        string needle,
        string sortBy,
        bool descending,
        bool rebuildChips)
    {
        Dictionary<string, int>? chipCounts = rebuildChips ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        int groupTotal = 0;
        string? altNeedle = needle.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && needle.Length > 2
            ? needle[2..]
            : null;

        var matched = new List<RowItem>(needle.Length == 0 && filterKey.Length == 0 && kind == TextureGroupKind.All ? source.Count : Math.Min(source.Count, 2048));
        foreach (var r in source)
        {
            bool ok = kind switch
            {
                TextureGroupKind.TtpfAll => r.Texture is not null,
                TextureGroupKind.Dictionaries => r.Entry?.Tag == "td",
                TextureGroupKind.PngImages => r.Entry?.Kind == ResourceKind.Png,
                TextureGroupKind.Store => ReferenceEquals(r.Store, storeFilter),
                _ => true,
            };
            if (!ok) continue;

            groupTotal++;
            string rowChip = TextureChipKey(r);
            if (chipCounts is not null)
            {
                chipCounts.TryGetValue(rowChip, out int cur);
                chipCounts[rowChip] = cur + 1;
            }
            if (filterKey.Length > 0 && !rowChip.Equals(filterKey, StringComparison.OrdinalIgnoreCase))
                continue;

            if (needle.Length > 0)
            {
                bool hit = r.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || r.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || r.Type.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || r.Location.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || r.Offset.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || (altNeedle is not null && (r.Name.Contains(altNeedle, StringComparison.OrdinalIgnoreCase)
                        || r.DisplayName.Contains(altNeedle, StringComparison.OrdinalIgnoreCase)));
                if (!hit) continue;
            }
            matched.Add(r);
        }

        Comparison<RowItem> cmp = sortBy switch
        {
            "Type / Format" => (a, b) => string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase),
            "Size (Largest)" => (a, b) => b.Size.CompareTo(a.Size),
            "Location" => (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase),
        };
        if (descending)
        {
            var baseCmp = cmp;
            cmp = (a, b) => baseCmp(b, a);
        }
        matched.Sort(cmp);

        int total = matched.Count;
        if (matched.Count > MaxListed)
            matched = matched.GetRange(0, MaxListed);

        List<ExtensionFilterChip>? chips = null;
        if (chipCounts is not null)
        {
            chips = [new ExtensionFilterChip { Key = string.Empty, Label = "All", Count = groupTotal, IsSelected = filterKey.Length == 0 }];
            foreach (var kv in chipCounts.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                chips.Add(new ExtensionFilterChip { Key = kv.Key, Label = kv.Key, Count = kv.Value, IsSelected = kv.Key.Equals(filterKey, StringComparison.OrdinalIgnoreCase) });
        }

        return (matched, total, chips);
    }

    private async Task LoadPreviewAsync(RowItem? row)
    {
        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        _decodeCts = null;

        _decodedTexture = null;
        _rawRgba = null;
        _rawW = 0;
        _rawH = 0;
        _rawPngBytes = null;
        PreviewZoom = null;
        ResetChannelFlags();
        OnPropertyChanged(nameof(CanFilterChannels));
        CanExportPng = false;
        HasPreviewError = false;
        PreviewError = string.Empty;
        DictTextures.Clear();
        SelectedDictTexture = null;
        HasDictionary = false;

        if (row is null)
        {
            IsPreviewLoading = false;
            PreviewImage = null;
            PreviewTitle = "No texture selected";
            PreviewSubtitle = "Select a texture or #td dictionary to preview it.";
            PreviewMeta = string.Empty;
            return;
        }

        var cts = _decodeCts = new CancellationTokenSource();
        var ct = cts.Token;

        IsPreviewLoading = true;
        PreviewImage = null;
        PreviewTitle = row.DisplayName;
        PreviewSubtitle = "Decoding...";
        PreviewMeta = $"{RowItem.FormatSize(row.Size)} · {row.Location}" + (string.IsNullOrEmpty(row.Offset) ? "" : $" · {row.Offset}");

        try
        {
            if (row.Texture is { } tex && row.Store is { } store)
            {
                if (!tex.Decodable)
                {
                    PreviewSubtitle = $"{tex.Width} x {tex.Height} · {tex.FormatName}";
                    PreviewError = "Not decodable (unsupported compression or tile mode).";
                    HasPreviewError = true;
                    IsPreviewLoading = false;
                    return;
                }

                var decoded = await Task.Run(() => TtpfDecoder.Decode(store, tex), ct);
                if (ct.IsCancellationRequested || _disposed || !ReferenceEquals(SelectedItem, row)) return;

                _decodedTexture = decoded;
                SetRawRgba(decoded.Rgba, (int)decoded.Width, (int)decoded.Height);
                CanExportPng = true;
                PreviewSubtitle = $"{tex.Width} x {tex.Height} · {tex.FormatName}" + (decoded.Mip > 0 ? $" · Mip {decoded.Mip}" : string.Empty);
                IsPreviewLoading = false;
                return;
            }

            if (row.Entry is { Tag: "td" } tdEntry)
            {
                string path = Path.Combine(_folderPath(), tdEntry.Archive);
                var textures = await Task.Run(() =>
                {
                    var res = RageResource.Load(path, tdEntry.ToCarved(), withGfx: true);
                    return TextureDictionary.Read(res).Values
                        .Select(t => new DictTexture(t.Name, t.Width, t.Height, TtpfFormats.DxgiName(t.Dxgi), t))
                        .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }, ct);
                if (ct.IsCancellationRequested || _disposed || !ReferenceEquals(SelectedItem, row)) return;

                if (textures.Count == 0)
                {
                    PreviewSubtitle = "Empty #td texture dictionary";
                    PreviewError = "No embedded textures found inside this dictionary.";
                    HasPreviewError = true;
                    IsPreviewLoading = false;
                    return;
                }

                foreach (var dt in textures)
                    DictTextures.Add(dt);
                HasDictionary = true;
                SelectedDictTexture = DictTextures[0];
                return;
            }

            if (row.Entry is { Kind: ResourceKind.Png } pngEntry)
            {
                string path = Path.Combine(_folderPath(), pngEntry.Archive);
                byte[] bytes = await Task.Run(() => RageResource.ReadAll(path, pngEntry.ToCarved()), ct);
                if (ct.IsCancellationRequested || _disposed || !ReferenceEquals(SelectedItem, row)) return;

                _rawPngBytes = bytes;
                using var ms = new MemoryStream(bytes);
                var bmp = new Bitmap(ms);
                PreviewImage = bmp;
                CanExportPng = true;
                PreviewSubtitle = $"{bmp.PixelSize.Width} x {bmp.PixelSize.Height} · PNG";
                IsPreviewLoading = false;
                return;
            }

            PreviewSubtitle = row.Type;
            PreviewError = "Unsupported texture entry.";
            HasPreviewError = true;
            IsPreviewLoading = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && ReferenceEquals(SelectedItem, row))
            {
                PreviewSubtitle = row.Type;
                PreviewError = $"Failed to decode: {ex.Message}";
                HasPreviewError = true;
                IsPreviewLoading = false;
            }
        }
    }

    private async Task DecodeDictTextureAsync(DictTexture? dt)
    {
        if (dt is null) return;
        var cts = _decodeCts;
        var ct = cts?.Token ?? CancellationToken.None;

        IsPreviewLoading = true;
        HasPreviewError = false;
        PreviewError = string.Empty;
        PreviewSubtitle = $"{DictTextures.Count:N0} texture(s) · {dt.Name} · decoding...";

        try
        {
            var decoded = await Task.Run(() => dt.Source.Decode(), ct);
            if (ct.IsCancellationRequested || _disposed || !ReferenceEquals(SelectedDictTexture, dt)) return;

            if (decoded is not { } tx)
            {
                _decodedTexture = null;
                _rawRgba = null;
                _rawW = 0;
                _rawH = 0;
                OnPropertyChanged(nameof(CanFilterChannels));
                PreviewImage = null;
                CanExportPng = false;
                PreviewSubtitle = $"{DictTextures.Count:N0} texture(s) · {dt.Name}";
                PreviewError = "Embedded texture could not be decoded.";
                HasPreviewError = true;
                IsPreviewLoading = false;
                return;
            }

            _decodedTexture = tx;
            SetRawRgba(tx.Rgba, (int)tx.Width, (int)tx.Height);
            CanExportPng = true;
            PreviewSubtitle = $"{DictTextures.Count:N0} texture(s) · {dt.Name} · {dt.Width} x {dt.Height} · {dt.Format}";
            IsPreviewLoading = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && ReferenceEquals(SelectedDictTexture, dt))
            {
                PreviewImage = null;
                CanExportPng = false;
                PreviewError = $"Failed to decode: {ex.Message}";
                HasPreviewError = true;
                IsPreviewLoading = false;
            }
        }
    }

    public string SuggestedExportFileName()
    {
        string stem = SelectedDictTexture is { } dt
            ? dt.Name
            : SelectedItem?.Entry?.Name ?? SelectedItem?.DisplayName ?? "texture";
        foreach (var c in Path.GetInvalidFileNameChars())
            stem = stem.Replace(c, '_');
        return $"{stem}.png";
    }

    public async Task ExportPngAsync(string outputPath)
    {
        try
        {
            if (_decodedTexture is { } tx)
            {
                await Task.Run(() => Png.Write(outputPath, tx.Rgba, tx.Width, tx.Height));
                _status($"Exported PNG: {outputPath}");
                return;
            }
            if (_rawPngBytes is { } bytes)
            {
                await File.WriteAllBytesAsync(outputPath, bytes);
                _status($"Exported PNG: {outputPath}");
                return;
            }
            _status("No decoded texture to export.");
        }
        catch (Exception ex)
        {
            _status($"PNG export failed: {ex.Message}");
        }
    }

    private void ResetChannelFlags()
    {
        _suppressChannelRebuild = true;
        try
        {
            ChannelR = true;
            ChannelG = true;
            ChannelB = true;
            ChannelA = true;
        }
        finally
        {
            _suppressChannelRebuild = false;
        }
    }

    private void SetRawRgba(byte[] rgba, int w, int h)
    {
        _rawRgba = rgba;
        _rawW = w;
        _rawH = h;
        OnPropertyChanged(nameof(CanFilterChannels));
        RebuildChannelImage();
    }

    private void RebuildChannelImage()
    {
        if (_suppressChannelRebuild || _rawRgba is null || _rawW <= 0 || _rawH <= 0) return;

        bool r = ChannelR, g = ChannelG, b = ChannelB, a = ChannelA;
        if (r && g && b && a)
        {
            PreviewImage = BitmapFactory.FromRgba(_rawRgba, _rawW, _rawH);
            return;
        }

        var src = _rawRgba;
        var dst = new byte[src.Length];
        int activeCount = (r ? 1 : 0) + (g ? 1 : 0) + (b ? 1 : 0) + (a ? 1 : 0);

        if (activeCount == 1)
        {
            int ch = r ? 0 : g ? 1 : b ? 2 : 3;
            for (int i = 0; i + 3 < src.Length; i += 4)
            {
                byte v = src[i + ch];
                dst[i] = v;
                dst[i + 1] = v;
                dst[i + 2] = v;
                dst[i + 3] = 255;
            }
        }
        else
        {
            for (int i = 0; i + 3 < src.Length; i += 4)
            {
                dst[i] = r ? src[i] : (byte)0;
                dst[i + 1] = g ? src[i + 1] : (byte)0;
                dst[i + 2] = b ? src[i + 2] : (byte)0;
                dst[i + 3] = a ? src[i + 3] : (byte)255;
            }
        }

        PreviewImage = BitmapFactory.FromRgba(dst, _rawW, _rawH);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        PreviewImage = null;
    }
}
