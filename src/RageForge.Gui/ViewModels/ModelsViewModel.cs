/* RAGEFORGE - 3D Models View Model */

using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Index;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class ModelGroupNode : ObservableObject
{
    public AssetCategory? Category { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Glyph { get; init; }

    [ObservableProperty] private int _count;
}

public sealed partial class ModelsViewModel : ViewModelBase, IDisposable
{
    private static readonly AssetCategory[] ModelCategories =
    [
        AssetCategory.Props,
        AssetCategory.Vehicles,
        AssetCategory.Weapons,
        AssetCategory.Characters,
        AssetCategory.Animals,
        AssetCategory.Clothing,
        AssetCategory.AirSea,
        AssetCategory.OtherModels,
    ];

    private readonly Func<IReadOnlyList<IndexEntry>> _index;
    private readonly Func<RowItem, RowItem> _annotate;
    private readonly Action<string> _status;
    private readonly List<ModelGroupNode> _allGroups = [];
    private List<RowItem> _all = [];
    private IReadOnlyList<IndexEntry>? _builtFrom;
    private int _builtCount = -1;
    private CancellationTokenSource? _filterCts;
    private int _buildVersion;
    private int _filterVersion;
    private bool _disposed;

    public ModelsViewModel(
        Func<IReadOnlyList<IndexEntry>> index,
        Func<RowItem, RowItem> annotate,
        Action<string> status)
    {
        _index = index;
        _annotate = annotate;
        _status = status;

        _allGroups.Add(new ModelGroupNode
        {
            Category = null,
            Name = "All Models",
            Description = "Every indexed 3D model resource in the selected categories",
            Glyph = "\uE7B8",
        });

        foreach (var category in ModelCategories)
        {
            _allGroups.Add(new ModelGroupNode
            {
                Category = category,
                Name = Categorizer.Label(category),
                Description = $"Indexed {Categorizer.Label(category).ToLowerInvariant()} resources",
                Glyph = GlyphFor(category),
            });
        }

        foreach (var g in _allGroups)
            Groups.Add(g);
        _selectedGroup = Groups[0];
    }

    public IReadOnlyList<string> SortOptions { get; } =
    [
        "Name",
        "Type",
        "Size (Largest)",
        "Location",
    ];

    public ObservableCollection<ModelGroupNode> Groups { get; } = [];
    public ObservableCollection<ExtensionFilterChip> FilterChips { get; } = [];
    [ObservableProperty] private bool _hasFilterChips;
    [ObservableProperty] private bool _hasOverflowChips;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterChipsMaxHeight), nameof(FilterChipsToggleText))]
    private bool _filterChipsExpanded;
    [ObservableProperty] private ModelGroupNode? _selectedGroup;

    public double FilterChipsMaxHeight => FilterChipsExpanded ? 240 : 28;
    public string FilterChipsToggleText => FilterChipsExpanded ? "Less ▴" : "More ▾";

    [ObservableProperty] private ObservableCollection<RowItem> _items = [];
    [ObservableProperty] private RowItem? _selectedItem;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private string _search = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameHeader), nameof(TypeHeader), nameof(SizeHeader), nameof(ArchiveHeader))]
    private string _sortBy = "Name";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameHeader), nameof(TypeHeader), nameof(SizeHeader), nameof(ArchiveHeader))]
    private bool _sortDescending;
    [ObservableProperty] private bool _isEmptyState;
    [ObservableProperty] private string _listInfo = "Open the Models tab after indexing to browse 3D resources.";

    private string _selectedFilterKey = string.Empty;

    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(Search) || _selectedFilterKey.Length > 0;
    public bool HasActiveFilterChip => _selectedFilterKey.Length > 0;
    public string ActiveFilterBadge => _selectedFilterKey.Length > 0 ? $"Filter: {_selectedFilterKey}" : string.Empty;
    public string SearchPlaceholder => _selectedFilterKey.Length > 0
        ? $"Filter {_selectedFilterKey} models..."
        : "Filter models by name, type, archive, or offset (0x...)...";
    public string NameHeader => FormatHeader("Name", "Name");
    public string TypeHeader => FormatHeader("Type", "Type");
    public string SizeHeader => FormatHeader("Size", "Size (Largest)", naturalDescending: true);
    public string ArchiveHeader => FormatHeader("Archive", "Location");

    private string FormatHeader(string label, string key, bool naturalDescending = false)
    {
        if (!string.Equals(SortBy, key, StringComparison.Ordinal))
            return label;
        bool desc = naturalDescending ? !SortDescending : SortDescending;
        return desc ? $"{label} ▼" : $"{label} ▲";
    }

    private void NotifyFilterChipState()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(HasActiveFilterChip));
        OnPropertyChanged(nameof(ActiveFilterBadge));
        OnPropertyChanged(nameof(SearchPlaceholder));
    }

    partial void OnSelectedGroupChanged(ModelGroupNode? value)
    {
        _selectedFilterKey = string.Empty;
        NotifyFilterChipState();
        _ = ApplyFilterAsync(rebuildChips: true);
    }

    partial void OnSortByChanged(string value) => _ = ApplyFilterAsync(rebuildChips: false);
    partial void OnSortDescendingChanged(bool value) => _ = ApplyFilterAsync(rebuildChips: false);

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

    public void Activate()
    {
        var source = _index();
        if (ReferenceEquals(_builtFrom, source) && _builtCount == source.Count)
            return;

        _builtFrom = source;
        _builtCount = source.Count;
        int version = Interlocked.Increment(ref _buildVersion);
        ListInfo = "Loading 3D models...";

        _ = Task.Run(() => BuildAll(source)).ContinueWith(t =>
        {
            if (_disposed || version != _buildVersion || t.IsFaulted || t.IsCanceled) return;
            var (rows, counts) = t.Result;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || version != _buildVersion) return;
                _all = rows;
                ApplyGroupCounts(counts);
                _ = ApplyFilterAsync(rebuildChips: true);
            });
        }, TaskScheduler.Default);
    }

    public void RefreshAnnotations()
    {
        if (_all.Count == 0) return;
        foreach (var row in _all)
            _annotate(row);
        _ = ApplyFilterAsync(rebuildChips: false);
    }

    private (List<RowItem> Rows, Dictionary<AssetCategory, int> Counts) BuildAll(IReadOnlyList<IndexEntry> source)
    {
        var rows = new List<RowItem>();
        var counts = new Dictionary<AssetCategory, int>(ModelCategories.Length);
        foreach (var entry in source)
        {
            if (!IsModelCategory(entry.Category))
                continue;
            rows.Add(_annotate(RowItem.ForEntry(entry)));
            counts.TryGetValue(entry.Category, out int cur);
            counts[entry.Category] = cur + 1;
        }
        return (rows, counts);
    }

    private void ApplyGroupCounts(Dictionary<AssetCategory, int> counts)
    {
        _allGroups[0].Count = _all.Count;
        for (int i = 1; i < _allGroups.Count; i++)
        {
            var category = _allGroups[i].Category;
            _allGroups[i].Count = category is { } c && counts.TryGetValue(c, out int n) ? n : 0;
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

    private async Task ApplyFilterAsync(bool rebuildChips = false)
    {
        var snapshot = _all;
        if (snapshot.Count == 0)
        {
            Items = [];
            SelectedItem = null;
            FilterChips.Clear();
            HasFilterChips = false;
            ListInfo = "No indexed 3D model resources.";
            return;
        }

        int version = Interlocked.Increment(ref _filterVersion);
        var category = SelectedGroup?.Category;
        var needle = Search.Trim();
        var sortBy = SortBy;
        var desc = SortDescending;
        var filterKey = _selectedFilterKey;

        var (list, chips) = await Task.Run(() => FilterAndSort(snapshot, category, filterKey, needle, sortBy, desc, rebuildChips));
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
            HasOverflowChips = FilterChips.Count > 6;
            if (!HasOverflowChips) FilterChipsExpanded = false;
        }

        var previous = SelectedItem;
        Items = new ObservableCollection<RowItem>(list);
        SelectedItem = previous is not null && list.Contains(previous) ? previous : null;
        IsEmptyState = list.Count == 0 && snapshot.Count > 0;
        ListInfo = $"{list.Count:N0} model resource(s)";
        if (list.Count > 0)
            _status($"Models: {list.Count:N0} resource(s)");
    }

    private static string ModelChipKey(RowItem r) =>
        r.Entry?.Tag is { Length: > 0 } tag ? $".#{tag}" : r.Type;

    private static (List<RowItem> Rows, List<ExtensionFilterChip>? Chips) FilterAndSort(
        List<RowItem> source,
        AssetCategory? category,
        string filterKey,
        string needle,
        string sortBy,
        bool descending,
        bool rebuildChips)
    {
        Dictionary<string, int>? chipCounts = rebuildChips ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        int groupTotal = 0;

        var list = new List<RowItem>(category is null && needle.Length == 0 && filterKey.Length == 0 ? source.Count : Math.Min(source.Count, 1024));
        foreach (var r in source)
        {
            if (category is { } c && r.Entry?.Category != c)
                continue;
            groupTotal++;
            string rowChip = ModelChipKey(r);
            if (chipCounts is not null)
            {
                chipCounts.TryGetValue(rowChip, out int cur);
                chipCounts[rowChip] = cur + 1;
            }
            if (filterKey.Length > 0 && !rowChip.Equals(filterKey, StringComparison.OrdinalIgnoreCase))
                continue;
            if (needle.Length > 0
                && !r.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !r.Type.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !r.Location.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !r.Offset.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(r);
        }

        Comparison<RowItem> cmp = sortBy switch
        {
            "Type" => (a, b) => string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase),
            "Size (Largest)" => (a, b) => b.Size.CompareTo(a.Size),
            "Location" => (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase),
        };

        if (descending)
        {
            var baseCmp = cmp;
            cmp = (a, b) => baseCmp(b, a);
        }

        list.Sort(cmp);

        List<ExtensionFilterChip>? chips = null;
        if (chipCounts is not null)
        {
            chips = [new ExtensionFilterChip { Key = string.Empty, Label = "All", Count = groupTotal, IsSelected = filterKey.Length == 0 }];
            foreach (var kv in chipCounts.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                chips.Add(new ExtensionFilterChip { Key = kv.Key, Label = kv.Key, Count = kv.Value, IsSelected = kv.Key.Equals(filterKey, StringComparison.OrdinalIgnoreCase) });
        }

        return (list, chips);
    }

    public static bool IsModelCategory(AssetCategory category) => category is
        AssetCategory.Props
        or AssetCategory.Vehicles
        or AssetCategory.Weapons
        or AssetCategory.Characters
        or AssetCategory.Animals
        or AssetCategory.Clothing
        or AssetCategory.AirSea
        or AssetCategory.OtherModels;

    private static string GlyphFor(AssetCategory category) => category switch
    {
        AssetCategory.Props => "\uE7B8",
        AssetCategory.Vehicles => "\uE804",
        AssetCategory.Weapons => "\uE7A8",
        AssetCategory.Characters => "\uE77B",
        AssetCategory.Animals => "\uE8FD",
        AssetCategory.Clothing => "\uE8D4",
        AssetCategory.AirSea => "\uE709",
        _ => "\uE7B8",
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _filterCts?.Cancel();
        _filterCts?.Dispose();
    }
}
