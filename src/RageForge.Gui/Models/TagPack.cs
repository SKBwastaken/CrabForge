/* RAGEFORGE - Portable Tag Packs (Export / Import) & Visibility Settings */

using System.IO;
using System.Text.Json;
using RageForge.Core.Audio;
using RageForge.Core.Index;
using RageForge.Core.Video;

namespace RageForge.Gui.Models;

public sealed record TagPackTranscript(
    string DetectedLanguage,
    string Transcript,
    string? TranscriptEnglish = null,
    List<string>? Keywords = null,
    double DurationSeconds = 0);

public sealed record TagPack(
    int FormatVersion,
    string? Name,
    Dictionary<string, string>? Labels,
    Dictionary<string, string>? Colors,
    Dictionary<string, string>? Notes,
    List<TagPreset>? Presets,
    Dictionary<string, TagPackTranscript>? Transcripts = null,
    JsonElement? Radio = null);

public static class TagPackService
{
    public const int CurrentFormatVersion = 1;
    public const string RadioPackFormat = "crabforge-radio-pack-v1";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RageForge");

    private static string RadioTranscriptsPath => Path.Combine(AppDataDir, "radio_transcripts.json");

    public static TagPack BuildExport(
        FavoritesStore store,
        PresetStore presets,
        bool includeLabels,
        bool includeColors,
        bool includeNotes,
        bool includePresets,
        IReadOnlySet<string>? allowedKeys = null,
        string? name = null,
        bool includeTranscripts = false,
        bool includeRadio = false)
    {
        static Dictionary<string, string>? Filter(Dictionary<string, string> source, IReadOnlySet<string>? allowed)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in source)
            {
                if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v) || Path.IsPathRooted(k))
                    continue;
                if (allowed is not null && !allowed.Contains(k))
                    continue;
                result[k] = v;
            }
            return result.Count > 0 ? result : null;
        }

        return new TagPack(
            CurrentFormatVersion,
            string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
            includeLabels ? Filter(store.GetAllLabelsSnapshot(), allowedKeys) : null,
            includeColors ? Filter(store.GetAllColorsSnapshot(), allowedKeys) : null,
            includeNotes ? Filter(store.GetAllNotesSnapshot(), allowedKeys) : null,
            includePresets && presets.Presets.Count > 0 ? [.. presets.Presets] : null,
            includeTranscripts ? BuildLocalTranscriptsSection() : null,
            includeRadio ? BuildLocalRadioSection() : null);
    }

    public static int GetLocalTranscriptsCount()
    {
        return BuildLocalTranscriptsSection()?.Count ?? 0;
    }

    public static Dictionary<string, TagPackTranscript>? BuildLocalTranscriptsSection()
    {
        var result = new Dictionary<string, TagPackTranscript>(StringComparer.Ordinal);

        // 1. Include any transcripts from enabled installed tag packs
        foreach (var (k, t) in TagPackOverlayStore.Shared.GetAllTranscriptsSnapshot())
            result[k] = t;

        // 2. Overlay local video_transcripts.json if present
        try
        {
            string localPath = VideoTranscriptStore.DefaultPath;
            if (File.Exists(localPath))
            {
                var fromFile = ParseVideoTranscriptsFile(File.ReadAllText(localPath));
                if (fromFile is not null)
                {
                    foreach (var (k, t) in fromFile)
                        result[k] = t;
                }
            }
        }
        catch { }

        return result.Count > 0 ? result : null;
    }

    public static (bool HasAny, string Summary) GetLocalRadioSummary()
    {
        var parts = new List<string>();
        if (File.Exists(RadioCatalogStore.UserCatalogPath)) parts.Add("catalog");
        if (File.Exists(RadioHostLinksData.DefaultPath)) parts.Add("intros/outros");
        if (File.Exists(RadioHostLinksData.DefaultCorrelationsPath)) parts.Add("ads/stingers/news");
        if (File.Exists(RadioTranscriptsPath)) parts.Add("transcripts");
        return (parts.Count > 0, string.Join(" + ", parts));
    }

    public static (bool HasAny, string Summary) DescribeRadioSection(JsonElement radio)
    {
        if (radio.ValueKind != JsonValueKind.Object)
            return (false, string.Empty);

        var parts = new List<string>();
        if (radio.TryGetProperty("catalog", out var catEl) && catEl.ValueKind == JsonValueKind.Object)
            parts.Add("catalog");
        if (radio.TryGetProperty("host_links", out var linksEl) && linksEl.ValueKind == JsonValueKind.Object)
            parts.Add("intros/outros");
        if (radio.TryGetProperty("correlations", out var corrEl) && corrEl.ValueKind == JsonValueKind.Object)
            parts.Add("ads/stingers/news");
        if (radio.TryGetProperty("transcripts", out var trEl) && trEl.ValueKind == JsonValueKind.Object)
            parts.Add("transcripts");
        return (parts.Count > 0, string.Join(" + ", parts));
    }

    public static JsonElement? BuildLocalRadioSection()
    {
        var sections = new (string Prop, string Path)[]
        {
            ("catalog", RadioCatalogStore.UserCatalogPath),
            ("host_links", RadioHostLinksData.DefaultPath),
            ("correlations", RadioHostLinksData.DefaultCorrelationsPath),
            ("transcripts", RadioTranscriptsPath),
        };

        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);
        writer.WriteStartObject();
        writer.WriteString("format", RadioPackFormat);

        int count = 0;
        foreach (var (prop, path) in sections)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                writer.WritePropertyName(prop);
                doc.RootElement.WriteTo(writer);
                count++;
            }
            catch { }
        }

        writer.WriteEndObject();
        writer.Flush();

        if (count == 0) return null;
        using var outDoc = JsonDocument.Parse(ms.ToArray());
        return outDoc.RootElement.Clone();
    }

    public static async Task<(RadioCatalogData? Catalog, List<string> Parts)> ApplyRadioImportAsync(JsonElement radio)
    {
        var parts = new List<string>();
        RadioCatalogData? importedCatalog = null;
        if (radio.ValueKind != JsonValueKind.Object)
            return (null, parts);

        Directory.CreateDirectory(AppDataDir);

        if (radio.TryGetProperty("catalog", out var catEl) && catEl.ValueKind == JsonValueKind.Object)
        {
            await File.WriteAllTextAsync(RadioCatalogStore.UserCatalogPath, catEl.GetRawText());
            importedCatalog = RadioCatalogStore.ImportFromFile(RadioCatalogStore.UserCatalogPath);
            parts.Add("catalog");
        }
        if (radio.TryGetProperty("host_links", out var linksEl) && linksEl.ValueKind == JsonValueKind.Object)
        {
            await File.WriteAllTextAsync(RadioHostLinksData.DefaultPath, linksEl.GetRawText());
            parts.Add("intros/outros");
        }
        if (radio.TryGetProperty("correlations", out var corrEl) && corrEl.ValueKind == JsonValueKind.Object)
        {
            await File.WriteAllTextAsync(RadioHostLinksData.DefaultCorrelationsPath, corrEl.GetRawText());
            parts.Add("ads/stingers/news");
        }
        if (radio.TryGetProperty("transcripts", out var trEl) && trEl.ValueKind == JsonValueKind.Object)
        {
            await File.WriteAllTextAsync(RadioTranscriptsPath, trEl.GetRawText());
            RadioTranscriptStore.Reload();
            parts.Add("transcripts");
        }

        return (importedCatalog, parts);
    }

    private static Dictionary<string, TagPackTranscript>? ParseVideoTranscriptsFile(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("videos", out var videosEl)
            || videosEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var parsed = VideoTranscriptStore.TryParse(ms);
        if (parsed is null || parsed.Count == 0)
            return null;

        var transcripts = new Dictionary<string, TagPackTranscript>(StringComparer.Ordinal);
        foreach (var row in videosEl.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            string vid = row.TryGetProperty("video_id", out var vidEl) && vidEl.ValueKind == JsonValueKind.String
                ? vidEl.GetString()?.Trim() ?? string.Empty : string.Empty;
            if (!VideoTranscriptStore.TryExtractOffset(vid, out ulong off)) continue;
            var entry = parsed.TryGetByOffset(off);
            if (entry is null || !entry.HasSpeech || string.IsNullOrWhiteSpace(entry.PrimaryEnglishText))
                continue;
            transcripts[$"0x{off:x}"] = new TagPackTranscript(
                entry.DetectedLanguage,
                entry.Transcript,
                entry.HasEnglishTranslation ? entry.TranscriptEnglish : null,
                entry.Keywords.Count > 0 ? [.. entry.Keywords] : null,
                entry.DurationSeconds);
        }

        return transcripts.Count > 0 ? transcripts : null;
    }

    private static JsonElement WrapRadioSection(string sectionName, JsonElement sectionValue)
    {
        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);
        writer.WriteStartObject();
        writer.WriteString("format", RadioPackFormat);
        writer.WritePropertyName(sectionName);
        sectionValue.WriteTo(writer);
        writer.WriteEndObject();
        writer.Flush();
        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }

    public static void SaveToFile(string path, TagPack pack)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(pack, JsonOpts));
    }

    public static TagPack? LoadFromFile(string path)
    {
        var json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        string fallbackName = Path.GetFileNameWithoutExtension(path).Trim();

        // 1. Standalone video_transcripts.json
        if (root.TryGetProperty("videos", out var videosEl) && videosEl.ValueKind == JsonValueKind.Array)
        {
            var transcripts = ParseVideoTranscriptsFile(json);
            if (transcripts is null || transcripts.Count == 0)
                return null;
            string name = fallbackName.Equals("video_transcripts", StringComparison.OrdinalIgnoreCase)
                ? "Video Transcripts"
                : fallbackName;
            return new TagPack(CurrentFormatVersion, name, null, null, null, null, transcripts);
        }

        // 2. Standalone CrabForge Radio Pack (crabforge-radio-pack-v1)
        if (root.TryGetProperty("format", out var fmtEl)
            && fmtEl.ValueKind == JsonValueKind.String
            && string.Equals(fmtEl.GetString(), RadioPackFormat, StringComparison.OrdinalIgnoreCase))
        {
            var radioEl = root.Clone();
            if (!DescribeRadioSection(radioEl).HasAny)
                return null;
            return new TagPack(CurrentFormatVersion, string.IsNullOrEmpty(fallbackName) ? "Radio Pack" : fallbackName, null, null, null, null, null, radioEl);
        }

        // 3. Standalone radio_host_links.json
        if (root.TryGetProperty("links", out var linksEl) && linksEl.ValueKind == JsonValueKind.Array)
        {
            return new TagPack(CurrentFormatVersion, "Radio Host Links", null, null, null, null, null, WrapRadioSection("host_links", root));
        }

        // 4. Standalone radio_correlations.json
        if (root.TryGetProperty("matches", out var matchesEl) && matchesEl.ValueKind == JsonValueKind.Array)
        {
            return new TagPack(CurrentFormatVersion, "Radio Correlations", null, null, null, null, null, WrapRadioSection("correlations", root));
        }

        // 5. Standalone radio_catalog.json
        if ((root.TryGetProperty("stations", out var stEl) && (stEl.ValueKind == JsonValueKind.Object || stEl.ValueKind == JsonValueKind.Array))
            || (root.TryGetProperty("recordings", out var recEl) && (recEl.ValueKind == JsonValueKind.Object || recEl.ValueKind == JsonValueKind.Array)))
        {
            return new TagPack(CurrentFormatVersion, "Radio Catalog", null, null, null, null, null, WrapRadioSection("catalog", root));
        }

        // 6. Standard or unified TagPack JSON
        var pack = JsonSerializer.Deserialize<TagPack>(json);
        if (pack is null)
            return null;

        bool hasContent = (pack.Labels?.Count ?? 0) > 0
            || (pack.Colors?.Count ?? 0) > 0
            || (pack.Notes?.Count ?? 0) > 0
            || (pack.Presets?.Count ?? 0) > 0
            || (pack.Transcripts?.Count ?? 0) > 0
            || (pack.Radio is { } r && DescribeRadioSection(r).HasAny);
        return hasContent ? pack : null;
    }

    public static (int Labels, int Colors, int Notes, int Presets) ApplyImport(
        TagPack pack,
        FavoritesStore store,
        PresetStore presets,
        bool overwriteExisting,
        bool importLabels,
        bool importColors,
        bool importNotes,
        bool importPresets)
    {
        var (l, c, n) = store.ImportTags(
            importLabels ? pack.Labels : null,
            importColors ? pack.Colors : null,
            importNotes ? pack.Notes : null,
            overwriteExisting);

        int pCount = 0;
        if (importPresets && pack.Presets is { Count: > 0 })
        {
            foreach (var preset in pack.Presets)
            {
                if (string.IsNullOrWhiteSpace(preset.Name)) continue;
                var existing = presets.Presets.FirstOrDefault(x =>
                    x.Id.Equals(preset.Id, StringComparison.Ordinal) ||
                    x.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
                if (existing is not null && !overwriteExisting)
                    continue;

                var toSave = existing is not null
                    ? preset with { Id = existing.Id }
                    : preset with { Id = string.IsNullOrWhiteSpace(preset.Id) ? Guid.NewGuid().ToString("N")[..8] : preset.Id };
                presets.AddOrUpdate(toSave);
                pCount++;
            }
        }

        return (l, c, n, pCount);
    }
}

public sealed class TagVisibilitySettings
{
    public const string TexturesCategoryKey = "Textures";
    public const string FoldersCategoryKey = "Folders";

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RageForge",
        "tag-visibility.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static TagVisibilitySettings Shared { get; } = new();

    public static IReadOnlyList<(string Key, string Label)> AllCategoryOptions { get; } =
    [
        ..Enum.GetValues<AssetCategory>().Select(c => (c.ToString(), Categorizer.Label(c))),
        (TexturesCategoryKey, "Textures (.ttpf)"),
        (FoldersCategoryKey, "Folders"),
    ];

    private sealed class PersistedState
    {
        public bool ShowCustomNames { get; set; } = true;
        public bool ShowColorTags { get; set; } = true;
        public List<string> DisabledCategories { get; set; } = [];
    }

    private readonly Lock _gate = new();
    private bool _showCustomNames = true;
    private bool _showColorTags = true;
    private readonly HashSet<string> _disabledCategories = new(StringComparer.OrdinalIgnoreCase);

    private TagVisibilitySettings() => Load();

    public event Action? Changed;

    public bool ShowCustomNames
    {
        get { lock (_gate) return _showCustomNames; }
        set
        {
            bool changed;
            lock (_gate)
            {
                changed = _showCustomNames != value;
                _showCustomNames = value;
                if (changed) SaveLocked();
            }
            if (changed) Changed?.Invoke();
        }
    }

    public bool ShowColorTags
    {
        get { lock (_gate) return _showColorTags; }
        set
        {
            bool changed;
            lock (_gate)
            {
                changed = _showColorTags != value;
                _showColorTags = value;
                if (changed) SaveLocked();
            }
            if (changed) Changed?.Invoke();
        }
    }

    public bool IsCategoryEnabled(string? categoryKey)
    {
        if (string.IsNullOrEmpty(categoryKey)) return true;
        lock (_gate) return !_disabledCategories.Contains(categoryKey);
    }

    public void SetCategoryEnabled(string categoryKey, bool enabled)
    {
        if (string.IsNullOrEmpty(categoryKey)) return;
        bool changed;
        lock (_gate)
        {
            changed = enabled
                ? _disabledCategories.Remove(categoryKey)
                : _disabledCategories.Add(categoryKey);
            if (changed) SaveLocked();
        }
        if (changed) Changed?.Invoke();
    }

    public void SetAllCategoriesEnabled(bool enabled)
    {
        bool changed = false;
        lock (_gate)
        {
            if (enabled)
            {
                if (_disabledCategories.Count > 0)
                {
                    _disabledCategories.Clear();
                    changed = true;
                }
            }
            else
            {
                foreach (var (key, _) in AllCategoryOptions)
                    changed |= _disabledCategories.Add(key);
            }
            if (changed) SaveLocked();
        }
        if (changed) Changed?.Invoke();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var state = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(SettingsPath));
            if (state is null) return;
            lock (_gate)
            {
                _showCustomNames = state.ShowCustomNames;
                _showColorTags = state.ShowColorTags;
                _disabledCategories.Clear();
                if (state.DisabledCategories is not null)
                {
                    foreach (var cat in state.DisabledCategories)
                    {
                        if (!string.IsNullOrWhiteSpace(cat))
                            _disabledCategories.Add(cat.Trim());
                    }
                }
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var state = new PersistedState
            {
                ShowCustomNames = _showCustomNames,
                ShowColorTags = _showColorTags,
                DisabledCategories = _disabledCategories.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            };
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(state, JsonOpts));
        }
        catch { }
    }
}

public sealed record InstalledTagPackInfo(
    string Id,
    string Name,
    string FileName,
    bool Enabled,
    int LabelCount,
    int ColorCount,
    int NoteCount,
    int TranscriptCount = 0);

public sealed class TagPackOverlayStore
{
    private static readonly string PacksDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RageForge",
        "tagpacks");

    private static readonly string ManifestPath = Path.Combine(PacksDir, "manifest.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static TagPackOverlayStore Shared { get; } = new();

    private sealed class LoadedPack
    {
        public required InstalledTagPackInfo Info { get; set; }
        public required Dictionary<string, string> Labels { get; init; }
        public required Dictionary<string, string> Colors { get; init; }
        public required Dictionary<string, string> Notes { get; init; }
        public required Dictionary<ulong, VideoTranscriptEntry> TranscriptsByOffset { get; init; }
    }

    private readonly Lock _gate = new();
    private readonly List<LoadedPack> _packs = [];

    public event Action? Changed;

    private TagPackOverlayStore() => Load();

    public IReadOnlyList<InstalledTagPackInfo> Packs
    {
        get { lock (_gate) return _packs.Select(p => p.Info).ToList(); }
    }

    public string? GetLabel(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_gate)
        {
            for (int i = _packs.Count - 1; i >= 0; i--)
            {
                if (_packs[i].Info.Enabled && _packs[i].Labels.TryGetValue(key, out var val))
                    return val;
            }
            return null;
        }
    }

    public string? GetColor(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_gate)
        {
            for (int i = _packs.Count - 1; i >= 0; i--)
            {
                if (_packs[i].Info.Enabled && _packs[i].Colors.TryGetValue(key, out var val))
                    return val;
            }
            return null;
        }
    }

    public string? GetNote(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_gate)
        {
            for (int i = _packs.Count - 1; i >= 0; i--)
            {
                if (_packs[i].Info.Enabled && _packs[i].Notes.TryGetValue(key, out var val))
                    return val;
            }
            return null;
        }
    }

    public VideoTranscriptEntry? GetTranscript(ulong offset)
    {
        if (offset == 0) return null;
        lock (_gate)
        {
            for (int i = _packs.Count - 1; i >= 0; i--)
            {
                if (_packs[i].Info.Enabled && _packs[i].TranscriptsByOffset.TryGetValue(offset, out var val))
                    return val;
            }
            return null;
        }
    }

    public bool HasAnyTranscriptPack
    {
        get
        {
            lock (_gate) return _packs.Any(p => p.TranscriptsByOffset.Count > 0);
        }
    }

    public Dictionary<string, TagPackTranscript> GetAllTranscriptsSnapshot()
    {
        var result = new Dictionary<string, TagPackTranscript>(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var pack in _packs)
            {
                if (!pack.Info.Enabled) continue;
                foreach (var (off, entry) in pack.TranscriptsByOffset)
                {
                    result[$"0x{off:x}"] = new TagPackTranscript(
                        entry.DetectedLanguage,
                        entry.Transcript,
                        entry.HasEnglishTranslation ? entry.TranscriptEnglish : null,
                        entry.Keywords.Count > 0 ? [.. entry.Keywords] : null,
                        entry.DurationSeconds);
                }
            }
        }
        return result;
    }

    public InstalledTagPackInfo InstallPack(
        TagPack source,
        string fallbackName,
        bool importLabels,
        bool importColors,
        bool importNotes,
        bool importTranscripts = true)
    {
        static Dictionary<string, string> Clean(Dictionary<string, string>? map)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (map is null) return dict;
            foreach (var (k, v) in map)
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v) && !Path.IsPathRooted(k))
                    dict[k.Trim()] = v.Trim();
            }
            return dict;
        }

        string name = !string.IsNullOrWhiteSpace(source.Name)
            ? source.Name.Trim()
            : Path.GetFileNameWithoutExtension(fallbackName).Trim();
        if (name.Length == 0) name = "Tag Pack";

        var labels = importLabels ? Clean(source.Labels) : new Dictionary<string, string>(StringComparer.Ordinal);
        var colors = importColors ? Clean(source.Colors) : new Dictionary<string, string>(StringComparer.Ordinal);
        var notes = importNotes ? Clean(source.Notes) : new Dictionary<string, string>(StringComparer.Ordinal);
        var rawTranscripts = new Dictionary<string, TagPackTranscript>(StringComparer.Ordinal);
        if (importTranscripts && source.Transcripts is { Count: > 0 })
        {
            foreach (var (k, v) in source.Transcripts)
            {
                if (!string.IsNullOrWhiteSpace(k) && v is not null
                    && (!string.IsNullOrWhiteSpace(v.Transcript) || !string.IsNullOrWhiteSpace(v.TranscriptEnglish)))
                {
                    rawTranscripts[k.Trim()] = v;
                }
            }
        }
        var transcriptsByOffset = IndexTranscripts(rawTranscripts);

        InstalledTagPackInfo info;
        lock (_gate)
        {
            var existing = _packs.FirstOrDefault(p => p.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            string id = existing?.Info.Id ?? Guid.NewGuid().ToString("N")[..10];
            string fileName = $"{id}.json";
            info = new InstalledTagPackInfo(id, name, fileName, Enabled: true, labels.Count, colors.Count, notes.Count, transcriptsByOffset.Count);

            var filteredPack = new TagPack(
                TagPackService.CurrentFormatVersion,
                name,
                labels.Count > 0 ? labels : null,
                colors.Count > 0 ? colors : null,
                notes.Count > 0 ? notes : null,
                null,
                rawTranscripts.Count > 0 ? rawTranscripts : null);

            Directory.CreateDirectory(PacksDir);
            TagPackService.SaveToFile(Path.Combine(PacksDir, fileName), filteredPack);

            if (existing is not null)
                _packs.Remove(existing);

            _packs.Add(new LoadedPack
            {
                Info = info,
                Labels = labels,
                Colors = colors,
                Notes = notes,
                TranscriptsByOffset = transcriptsByOffset,
            });

            SaveManifestLocked();
        }

        Changed?.Invoke();
        return info;
    }

    private static Dictionary<ulong, VideoTranscriptEntry> IndexTranscripts(Dictionary<string, TagPackTranscript>? raw)
    {
        var map = new Dictionary<ulong, VideoTranscriptEntry>();
        if (raw is null || raw.Count == 0) return map;
        foreach (var (k, t) in raw)
        {
            if (t is null || !VideoTranscriptStore.TryExtractOffset(k, out ulong off)) continue;
            string orig = t.Transcript?.Trim() ?? string.Empty;
            string en = t.TranscriptEnglish?.Trim() ?? string.Empty;
            if (orig.Length == 0 && en.Length == 0) continue;
            map[off] = new VideoTranscriptEntry(
                k,
                off,
                string.IsNullOrWhiteSpace(t.DetectedLanguage) ? "en" : t.DetectedLanguage.Trim(),
                HasAudio: true,
                HasSpeech: true,
                t.DurationSeconds,
                orig.Length > 0 ? orig : en,
                en,
                t.Keywords ?? []);
        }
        return map;
    }

    public void SetPackEnabled(string id, bool enabled)
    {
        bool changed = false;
        lock (_gate)
        {
            var pack = _packs.FirstOrDefault(p => p.Info.Id.Equals(id, StringComparison.Ordinal));
            if (pack is not null && pack.Info.Enabled != enabled)
            {
                pack.Info = pack.Info with { Enabled = enabled };
                SaveManifestLocked();
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public void SetAllPacksEnabled(bool enabled)
    {
        bool changed = false;
        lock (_gate)
        {
            foreach (var pack in _packs)
            {
                if (pack.Info.Enabled != enabled)
                {
                    pack.Info = pack.Info with { Enabled = enabled };
                    changed = true;
                }
            }
            if (changed) SaveManifestLocked();
        }
        if (changed) Changed?.Invoke();
    }

    public bool RemovePack(string id)
    {
        bool removed = false;
        lock (_gate)
        {
            var pack = _packs.FirstOrDefault(p => p.Info.Id.Equals(id, StringComparison.Ordinal));
            if (pack is not null)
            {
                _packs.Remove(pack);
                try
                {
                    var file = Path.Combine(PacksDir, pack.Info.FileName);
                    if (File.Exists(file)) File.Delete(file);
                }
                catch { }
                SaveManifestLocked();
                removed = true;
            }
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(ManifestPath)) return;
            var infos = JsonSerializer.Deserialize<List<InstalledTagPackInfo>>(File.ReadAllText(ManifestPath));
            if (infos is null) return;

            lock (_gate)
            {
                _packs.Clear();
                foreach (var info in infos)
                {
                    var path = Path.Combine(PacksDir, info.FileName);
                    if (!File.Exists(path)) continue;
                    var pack = TagPackService.LoadFromFile(path);
                    if (pack is null) continue;
                    var labels = pack.Labels is not null
                        ? new Dictionary<string, string>(pack.Labels, StringComparer.Ordinal)
                        : new Dictionary<string, string>(StringComparer.Ordinal);
                    var colors = pack.Colors is not null
                        ? new Dictionary<string, string>(pack.Colors, StringComparer.Ordinal)
                        : new Dictionary<string, string>(StringComparer.Ordinal);
                    var notes = pack.Notes is not null
                        ? new Dictionary<string, string>(pack.Notes, StringComparer.Ordinal)
                        : new Dictionary<string, string>(StringComparer.Ordinal);
                    var transcripts = IndexTranscripts(pack.Transcripts);
                    _packs.Add(new LoadedPack
                    {
                        Info = info with { LabelCount = labels.Count, ColorCount = colors.Count, NoteCount = notes.Count, TranscriptCount = transcripts.Count },
                        Labels = labels,
                        Colors = colors,
                        Notes = notes,
                        TranscriptsByOffset = transcripts,
                    });
                }
            }
        }
        catch { }
    }

    private void SaveManifestLocked()
    {
        try
        {
            Directory.CreateDirectory(PacksDir);
            var infos = _packs.Select(p => p.Info).ToList();
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(infos, JsonOpts));
        }
        catch { }
    }
}
