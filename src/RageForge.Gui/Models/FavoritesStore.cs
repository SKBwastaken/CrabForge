/* RAGEFORGE - Favorites Store */

using System.IO;
using System.Text.Json;
using RageForge.Core.Index;
using RageForge.Core.Ttpf;

namespace RageForge.Gui.Models;

public sealed record FavoriteEntry(
    string Key,
    string Label,
    string OriginalName,
    string Type,
    ulong Size,
    string Location);

public sealed class FavoritesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly string StorePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "favorites.json");

    private static readonly string NotesPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "notes.json");

    private static readonly string LabelsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "labels.json");

    private static readonly string ColorsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "colors.json");

    private readonly Lock _gate = new();
    private readonly Dictionary<string, FavoriteEntry> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _notes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _colors = new(StringComparer.Ordinal);

    public event Action? Changed;

    public FavoritesStore()
    {
        Load();
        TagPackOverlayStore.Shared.Changed += () => Changed?.Invoke();
    }

    public static string KeyOf(IndexEntry e) => $"{e.Archive}@0x{e.Offset:x}";

    public static string KeyOf(TtpfStore store, TtpfTexture t, string gameRoot)
    {
        var rel = string.IsNullOrEmpty(gameRoot)
            ? Path.GetFileName(store.Path)
            : Path.GetRelativePath(gameRoot, store.Path).Replace('\\', '/');
        return $"{rel}#{t.HashHex}";
    }

    public static string? KeyOf(RowItem row, string gameRoot) =>
        row.Entry is { } e ? KeyOf(e)
        : row.Texture is { } t && row.Store is { } s ? KeyOf(s, t, gameRoot)
        : row.FavoriteKey;

    public int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    public IReadOnlyList<FavoriteEntry> All
    {
        get { lock (_gate) return [.. _items.Values]; }
    }

    public bool Contains(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        lock (_gate) return _items.ContainsKey(key);
    }

    public FavoriteEntry? TryGet(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_gate) return _items.GetValueOrDefault(key);
    }

    public void Set(FavoriteEntry entry)
    {
        lock (_gate)
        {
            _items[entry.Key] = entry;
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public bool Remove(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        bool removed;
        lock (_gate)
        {
            removed = _items.Remove(key);
            if (removed) SaveLocked();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    public string? GetNote(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        string? local;
        lock (_gate) local = _notes.GetValueOrDefault(key);
        return local ?? TagPackOverlayStore.Shared.GetNote(key);
    }

    public void SetNote(string? key, string? note)
    {
        if (string.IsNullOrEmpty(key)) return;
        var clean = note?.Trim();
        lock (_gate)
        {
            if (string.IsNullOrEmpty(clean))
                _notes.Remove(key);
            else
                _notes[key] = clean;
            SaveNotesLocked();
        }
        Changed?.Invoke();
    }

    public string? GetLabel(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        string? local;
        lock (_gate) local = _labels.GetValueOrDefault(key);
        return local ?? TagPackOverlayStore.Shared.GetLabel(key);
    }

    public int NextNumberForBase(string baseName, IReadOnlySet<string>? excludeKeys = null)
    {
        var cleanBase = baseName.Trim();
        if (string.IsNullOrEmpty(cleanBase)) return 1;

        var prefix = cleanBase + " (";
        int max = 0;

        void Consider(string key, string? label)
        {
            if (excludeKeys is not null && excludeKeys.Contains(key))
                return;
            if (string.IsNullOrWhiteSpace(label))
                return;
            var trimmed = label.Trim();
            if (trimmed.Equals(cleanBase, StringComparison.OrdinalIgnoreCase))
            {
                if (max < 1) max = 1;
                return;
            }
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(')'))
            {
                var numSpan = trimmed.AsSpan(prefix.Length, trimmed.Length - prefix.Length - 1);
                if (int.TryParse(numSpan, out int n) && n > max)
                    max = n;
            }
        }

        lock (_gate)
        {
            foreach (var kv in _labels)
                Consider(kv.Key, kv.Value);
            foreach (var kv in _items)
                Consider(kv.Key, kv.Value.Label);
            foreach (var kv in _notes)
                Consider(kv.Key, kv.Value);
        }

        return max + 1;
    }

    public void SetLabel(string? key, string? label)
    {
        if (string.IsNullOrEmpty(key)) return;
        var clean = label?.Trim();
        lock (_gate)
        {
            if (string.IsNullOrEmpty(clean))
            {
                _labels.Remove(key);
            }
            else
            {
                _labels[key] = clean;
                if (_items.TryGetValue(key, out var fav))
                {
                    _items[key] = fav with { Label = clean };
                    SaveLocked();
                }
            }
            SaveLabelsLocked();
        }
        Changed?.Invoke();
    }

    public void SetLabelsBatch(IEnumerable<(string Key, string? Label)> updates)
    {
        bool favsChanged = false;
        lock (_gate)
        {
            foreach (var (key, label) in updates)
            {
                if (string.IsNullOrEmpty(key)) continue;
                var clean = label?.Trim();
                if (string.IsNullOrEmpty(clean))
                {
                    _labels.Remove(key);
                }
                else
                {
                    _labels[key] = clean;
                    if (_items.TryGetValue(key, out var fav))
                    {
                        _items[key] = fav with { Label = clean };
                        favsChanged = true;
                    }
                }
            }
            if (favsChanged) SaveLocked();
            SaveLabelsLocked();
        }
        Changed?.Invoke();
    }

    public string? GetColor(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        string? local;
        lock (_gate) local = _colors.GetValueOrDefault(key);
        return local ?? TagPackOverlayStore.Shared.GetColor(key);
    }

    public Dictionary<string, string> GetAllLabelsSnapshot()
    {
        lock (_gate) return new Dictionary<string, string>(_labels, StringComparer.Ordinal);
    }

    public Dictionary<string, string> GetAllColorsSnapshot()
    {
        lock (_gate) return new Dictionary<string, string>(_colors, StringComparer.Ordinal);
    }

    public Dictionary<string, string> GetAllNotesSnapshot()
    {
        lock (_gate) return new Dictionary<string, string>(_notes, StringComparer.Ordinal);
    }

    public (int Labels, int Colors, int Notes) ImportTags(
        IReadOnlyDictionary<string, string>? labels,
        IReadOnlyDictionary<string, string>? colors,
        IReadOnlyDictionary<string, string>? notes,
        bool overwriteExisting)
    {
        int addedLabels = 0, addedColors = 0, addedNotes = 0;
        bool favsChanged = false;

        lock (_gate)
        {
            if (labels is { Count: > 0 })
            {
                foreach (var (k, v) in labels)
                {
                    if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v) || Path.IsPathRooted(k))
                        continue;
                    if (!overwriteExisting && _labels.ContainsKey(k))
                        continue;
                    var clean = v.Trim();
                    _labels[k] = clean;
                    addedLabels++;
                    if (_items.TryGetValue(k, out var fav))
                    {
                        _items[k] = fav with { Label = clean };
                        favsChanged = true;
                    }
                }
                if (addedLabels > 0) SaveLabelsLocked();
                if (favsChanged) SaveLocked();
            }

            if (colors is { Count: > 0 })
            {
                foreach (var (k, v) in colors)
                {
                    if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v) || Path.IsPathRooted(k))
                        continue;
                    if (!overwriteExisting && _colors.ContainsKey(k))
                        continue;
                    _colors[k] = v.Trim();
                    addedColors++;
                }
                if (addedColors > 0) SaveColorsLocked();
            }

            if (notes is { Count: > 0 })
            {
                foreach (var (k, v) in notes)
                {
                    if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v) || Path.IsPathRooted(k))
                        continue;
                    if (!overwriteExisting && _notes.ContainsKey(k))
                        continue;
                    _notes[k] = v.Trim();
                    addedNotes++;
                }
                if (addedNotes > 0) SaveNotesLocked();
            }
        }

        if (addedLabels > 0 || addedColors > 0 || addedNotes > 0)
            Changed?.Invoke();

        return (addedLabels, addedColors, addedNotes);
    }

    public void SetColorsBatch(IEnumerable<(string Key, string? HexColor)> updates)
        => SetLabelsAndColorsBatch(null, updates);

    public void SetLabelsAndColorsBatch(
        IEnumerable<(string Key, string? Label)>? labelUpdates,
        IEnumerable<(string Key, string? HexColor)>? colorUpdates)
    {
        bool labelsChanged = false;
        bool favsChanged = false;
        bool colorsChanged = false;

        lock (_gate)
        {
            if (labelUpdates is not null)
            {
                foreach (var (key, label) in labelUpdates)
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    var clean = label?.Trim();
                    if (string.IsNullOrEmpty(clean))
                    {
                        labelsChanged |= _labels.Remove(key);
                    }
                    else
                    {
                        _labels[key] = clean;
                        labelsChanged = true;
                        if (_items.TryGetValue(key, out var fav))
                        {
                            _items[key] = fav with { Label = clean };
                            favsChanged = true;
                        }
                    }
                }
                if (favsChanged) SaveLocked();
                if (labelsChanged) SaveLabelsLocked();
            }

            if (colorUpdates is not null)
            {
                foreach (var (key, hexColor) in colorUpdates)
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    var clean = hexColor?.Trim();
                    if (string.IsNullOrEmpty(clean))
                        colorsChanged |= _colors.Remove(key);
                    else
                    {
                        _colors[key] = clean;
                        colorsChanged = true;
                    }
                }
                if (colorsChanged) SaveColorsLocked();
            }
        }

        if (labelsChanged || favsChanged || colorsChanged)
            Changed?.Invoke();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(StorePath))
            {
                var json = File.ReadAllText(StorePath);
                var list = JsonSerializer.Deserialize<List<FavoriteEntry>>(json);
                if (list is not null)
                {
                    lock (_gate)
                    {
                        _items.Clear();
                        foreach (var item in list)
                        {
                            if (!string.IsNullOrWhiteSpace(item.Key))
                                _items[item.Key] = item;
                        }
                    }
                }
            }
            if (File.Exists(NotesPath))
            {
                var nJson = File.ReadAllText(NotesPath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(nJson);
                if (dict is not null)
                {
                    lock (_gate)
                    {
                        _notes.Clear();
                        foreach (var (k, v) in dict)
                        {
                            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                                _notes[k] = v;
                        }
                    }
                }
            }
            if (File.Exists(LabelsPath))
            {
                var lJson = File.ReadAllText(LabelsPath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(lJson);
                if (dict is not null)
                {
                    lock (_gate)
                    {
                        _labels.Clear();
                        foreach (var (k, v) in dict)
                        {
                            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                                _labels[k] = v;
                        }
                    }
                }
            }
            if (File.Exists(ColorsPath))
            {
                var cJson = File.ReadAllText(ColorsPath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(cJson);
                if (dict is not null)
                {
                    lock (_gate)
                    {
                        _colors.Clear();
                        foreach (var (k, v) in dict)
                        {
                            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                                _colors[k] = v;
                        }
                    }
                }
            }
        }
        catch
        {
        }
    }

    private void SaveColorsLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ColorsPath)!);
            var json = JsonSerializer.Serialize(_colors, JsonOptions);
            File.WriteAllText(ColorsPath, json);
        }
        catch
        {
        }
    }

    private void SaveLabelsLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LabelsPath)!);
            var json = JsonSerializer.Serialize(_labels, JsonOptions);
            File.WriteAllText(LabelsPath, json);
        }
        catch
        {
        }
    }

    private void SaveNotesLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NotesPath)!);
            var json = JsonSerializer.Serialize(_notes, JsonOptions);
            File.WriteAllText(NotesPath, json);
        }
        catch
        {
        }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var json = JsonSerializer.Serialize(_items.Values.OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ToList(), JsonOptions);
            File.WriteAllText(StorePath, json);
        }
        catch
        {
        }
    }
}
