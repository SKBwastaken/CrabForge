/* RAGEFORGE - 3D Model Preview View Model */

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Imaging;
using RageForge.Core.Index;
using RageForge.Core.Model;
using RageForge.Core.Ttpf;
using RageForge.Gui.Imaging;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class ModelTextureRelation : ObservableObject, IDisposable
{
    private bool _thumbAttempted;
    private bool _disposed;

    public required string Role { get; init; }
    public required string Name { get; init; }
    public required string Details { get; init; }
    public required string Source { get; init; }
    public required string SafeFileStem { get; init; }
    public ulong? Hash { get; init; }
    public TtpfStore? Store { get; init; }
    public TtpfTexture? Texture { get; init; }
    public DecodedTexture? EmbeddedDecoded { get; init; }
    public EmbeddedTexture? EmbeddedSource { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    private Bitmap? _previewThumbnail;

    [ObservableProperty] private bool _isLoadingThumbnail;

    public bool HasThumbnail => PreviewThumbnail is not null;

    public bool CanExport => (Store is not null && Texture is { Decodable: true })
        || EmbeddedDecoded is not null
        || EmbeddedSource is not null;

    public bool CanOpenInTextures => Store is not null && Texture is not null;

    public string RoleBadgeColor => Role switch
    {
        "Albedo" => "#2563EB",
        "Normal" => "#7C3AED",
        "Terrain" => "#059669",
        "Embedded" => "#D97706",
        _ => "#4B5563",
    };

    public async Task EnsureThumbnailAsync()
    {
        if (_disposed || _thumbAttempted || !CanExport) return;
        _thumbAttempted = true;
        IsLoadingThumbnail = true;
        try
        {
            var decoded = await Task.Run(() =>
            {
                try
                {
                    if (Store is { } store && Texture is { Decodable: true } tex)
                        return TtpfDecoder.Decode(store, tex, maxDim: 384);
                    if (EmbeddedSource is { } em)
                        return em.Decode(384);
                    return EmbeddedDecoded;
                }
                catch
                {
                    return (DecodedTexture?)null;
                }
            });

            if (_disposed) return;
            if (decoded is { } tx)
                PreviewThumbnail = BitmapFactory.FromRgba(tx.Rgba, (int)tx.Width, (int)tx.Height);
        }
        finally
        {
            if (!_disposed)
                IsLoadingThumbnail = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var bmp = PreviewThumbnail;
        PreviewThumbnail = null;
        bmp?.Dispose();
    }
}

public sealed partial class ModelPreviewViewModel : ObservableObject, IDisposable
{
    private readonly Func<string> _gameRoot;
    private readonly Func<Task<TextureCatalog>> _catalog;
    private readonly Func<ModelLookup> _modelEntries;
    private readonly FavoritesStore _favorites;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private bool _suppressGeometry;
    private bool _disposed;

    public ModelPreviewViewModel(
        Func<string> gameRoot,
        Func<Task<TextureCatalog>> catalog,
        Func<ModelLookup> modelEntries,
        FavoritesStore favorites)
    {
        _gameRoot = gameRoot;
        _catalog = catalog;
        _modelEntries = modelEntries;
        _favorites = favorites;
        GeometryOptions.Add("All");
    }

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _title = "No model selected";
    [ObservableProperty] private string _meshStats = "No model loaded";
    [ObservableProperty] private string _textureStats = string.Empty;
    [ObservableProperty] private string _archiveInfo = string.Empty;
    [ObservableProperty] private bool _autoRotate;
    [ObservableProperty] private bool _wireframe;
    [ObservableProperty] private bool _texturesEnabled = true;
    [ObservableProperty] private bool _lockCamera;
    [ObservableProperty] private bool _showLayers;
    [ObservableProperty] private bool _showRelations;
    [ObservableProperty] private bool _isSceneMode;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeOfDayText))]
    private double _timeOfDay = 13.0;
    [ObservableProperty] private bool _showWater = true;
    [ObservableProperty] private string _selectedGeometry = "All";
    [ObservableProperty] private PreviewViewModel? _preview;
    [ObservableProperty] private RowItem? _currentRow;

    public string TimeOfDayText
    {
        get
        {
            double t = ((TimeOfDay % 24.0) + 24.0) % 24.0;
            int h = (int)t;
            int m = (int)((t - h) * 60);
            return $"{h:00}:{m:00}";
        }
    }

    public static bool IsPreviewable3D(AssetCategory category) =>
        ModelsViewModel.IsModelCategory(category)
        || category is AssetCategory.World or AssetCategory.MapPlacements or AssetCategory.Interiors;

    public ObservableCollection<string> GeometryOptions { get; } = [];
    public ObservableCollection<ModelTextureRelation> TextureRelations { get; } = [];
    public bool HasGeometrySelector => GeometryOptions.Count > 1;
    public bool HasLayers => Preview?.MeshLayers.Count > 1;
    public string LayersButtonText => Preview?.MeshLayers.Count is > 0 and var n ? $"Layers ({n})" : "Layers";
    public bool HasRelations => TextureRelations.Count > 0;

    [RelayCommand]
    private void SoloLayer(MeshLayerItem? layer)
    {
        if (layer is not null)
            Preview?.ShowMeshLayer(layer.Index);
    }

    [RelayCommand]
    private void ShowAllLayers() => Preview?.ShowAllMeshesCommand.Execute(null);

    [RelayCommand]
    private void HideAllLayers() => Preview?.HideAllMeshesCommand.Execute(null);
    public bool CanExportAllRelations => TextureRelations.Any(r => r.CanExport);
    public string RelationsButtonText => TextureRelations.Count > 0 ? $"Relations ({TextureRelations.Count})" : "Relations";
    public bool HasTextureStats => !string.IsNullOrEmpty(TextureStats);
    public bool HasArchiveInfo => !string.IsNullOrEmpty(ArchiveInfo);
    public bool CanFavorite => Preview is { CanFavorite: true };
    public bool IsFavorite => Preview?.IsFavorite == true;
    public string FavoriteGlyph => Preview?.FavoriteGlyph ?? "\uE734";
    public string FavoriteTip => Preview?.FavoriteTip ?? "Add to Favorites";

    partial void OnTextureStatsChanged(string value) => OnPropertyChanged(nameof(HasTextureStats));
    partial void OnArchiveInfoChanged(string value) => OnPropertyChanged(nameof(HasArchiveInfo));

    public void Load(RowItem row)
    {
        if (row.Entry is not { } entry || !IsPreviewable3D(entry.Category))
            return;
        _ = LoadAsync(row);
    }

    private async Task LoadAsync(RowItem row)
    {
        if (_disposed) return;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        int generation = ++_generation;

        IsOpen = true;
        IsLoading = true;
        IsSceneMode = row.Entry?.Category is AssetCategory.MapPlacements or AssetCategory.Interiors;
        CurrentRow = row;
        Title = row.DisplayName;
        MeshStats = IsSceneMode ? "Loading world block..." : "Loading model...";
        TextureStats = string.Empty;
        ArchiveInfo = row.Entry is { } e
            ? $"{e.Archive} · {RowItem.FormatSize(e.Size)}"
            : string.Empty;
        GeometryOptions.Clear();
        GeometryOptions.Add("All");
        _suppressGeometry = true;
        SelectedGeometry = "All";
        _suppressGeometry = false;
        OnPropertyChanged(nameof(HasGeometrySelector));
        OnPropertyChanged(nameof(HasLayers));
        OnPropertyChanged(nameof(LayersButtonText));
        ClearRelations();

        var old = Preview;
        var preview = new PreviewViewModel(
            row,
            _gameRoot(),
            _catalog,
            _modelEntries,
            [row],
            0,
            _favorites);
        Preview = preview;
        old?.Dispose();

        try
        {
            await preview.LoadAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            MeshStats = $"Model preview failed: {ex.Message}";
        }

        if (cts.IsCancellationRequested || generation != _generation || _disposed || !ReferenceEquals(Preview, preview))
        {
            preview.Dispose();
            return;
        }

        IsLoading = false;
        UpdateStats(preview);
        if (preview.Scene is not null)
        {
            MeshStats = string.IsNullOrWhiteSpace(preview.Info) ? "World scene loaded" : preview.Info;
        }
        else if (preview.Meshes is not { Count: > 0 })
        {
            if (preview.Info.StartsWith("Failed:", StringComparison.Ordinal))
                MeshStats = preview.Info;
            return;
        }

        foreach (var layer in preview.MeshLayers)
            GeometryOptions.Add(layer.Label);
        OnPropertyChanged(nameof(HasGeometrySelector));
        OnPropertyChanged(nameof(HasLayers));
        OnPropertyChanged(nameof(LayersButtonText));
        await PopulateRelationsAsync(preview, generation, cts.Token);
    }

    private void ClearRelations()
    {
        foreach (var r in TextureRelations)
            r.Dispose();
        TextureRelations.Clear();
        OnPropertyChanged(nameof(HasRelations));
        OnPropertyChanged(nameof(CanExportAllRelations));
        OnPropertyChanged(nameof(RelationsButtonText));
    }

    private async Task PopulateRelationsAsync(PreviewViewModel preview, int generation, CancellationToken ct)
    {
        if (preview.Meshes is not { Count: > 0 } meshes)
            return;

        TextureCatalog? catalog = null;
        try
        {
            catalog = await _catalog();
        }
        catch
        {
        }
        if (ct.IsCancellationRequested || generation != _generation || _disposed) return;

        var built = await Task.Run(() => BuildTextureRelations(meshes, catalog), ct);
        if (ct.IsCancellationRequested || generation != _generation || _disposed) return;

        TextureRelations.Clear();
        foreach (var r in built)
            TextureRelations.Add(r);
        OnPropertyChanged(nameof(HasRelations));
        OnPropertyChanged(nameof(CanExportAllRelations));
        OnPropertyChanged(nameof(RelationsButtonText));
    }

    private static List<ModelTextureRelation> BuildTextureRelations(IReadOnlyList<DecodedMesh> meshes, TextureCatalog? catalog)
    {
        var result = new List<ModelTextureRelation>();
        var seenHashes = new HashSet<ulong>();
        var seenEmbedded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddHash(ulong hash, string role)
        {
            if (hash == 0 || !seenHashes.Add(hash)) return;
            var hit = catalog?.FindEntry(hash);
            string hashHex = $"0x{hash:x16}";
            string name = hit is { } e
                ? (HashNamesStore.TryGet(e.Texture.HashHex) ?? e.Texture.HashHex)
                : (HashNamesStore.TryGet(hashHex) ?? hashHex);
            string details = hit is { } h
                ? $"{h.Texture.Width}x{h.Texture.Height} · {h.Texture.FormatName}"
                : "Not found in .ttpf catalog";
            string source = hit is { } s ? Path.GetFileName(s.Store.Path) : "Missing";
            result.Add(new ModelTextureRelation
            {
                Role = role,
                Name = name,
                Details = details,
                Source = source,
                SafeFileStem = SanitizeStem(name),
                Hash = hash,
                Store = hit?.Store,
                Texture = hit?.Texture,
            });
        }

        void AddEmbedded(string? name, DecodedTexture? decoded, EmbeddedTexture? embedded, string role)
        {
            string displayName = string.IsNullOrWhiteSpace(name) ? "embedded_texture" : name;
            if (!seenEmbedded.Add(displayName)) return;
            string details = decoded is { } d
                ? $"{d.Width}x{d.Height} · Embedded RGBA"
                : embedded is { } em
                    ? $"{em.Width}x{em.Height} · {TtpfFormats.DxgiName(em.Dxgi)}"
                    : "Embedded";
            result.Add(new ModelTextureRelation
            {
                Role = role,
                Name = displayName,
                Details = details,
                Source = "Embedded",
                SafeFileStem = SanitizeStem(displayName),
                EmbeddedDecoded = decoded,
                EmbeddedSource = embedded,
            });
        }

        // 1. Primary Albedo textures
        foreach (var m in meshes)
        {
            if (m.TextureHash is { } h)
                AddHash(h, "Albedo");
            else if (m.Texture is not null || !string.IsNullOrWhiteSpace(m.TextureName))
                AddEmbedded(m.TextureName, m.Texture, null, "Embedded");
        }

        // 2. Normal maps
        foreach (var m in meshes)
        {
            if (m.NormalHash is { } nh)
                AddHash(nh, "Normal");
        }

        // 3. Terrain masks & layers
        foreach (var m in meshes)
        {
            if (m.TerrainMaterial is { } tm)
            {
                AddHash(tm.Mask, "Terrain");
                foreach (var lh in tm.Layers)
                    AddHash(lh, "Terrain");
            }
        }

        // 4. Other referenced material slots & embedded candidates
        foreach (var m in meshes)
        {
            foreach (var h in m.TextureHashes)
                AddHash(h, "Material");
            foreach (var p in m.TextureParams)
                AddHash(p.Hash, "Material");
            foreach (var (h, em) in m.TextureCandidates)
            {
                if (h is { } ch)
                    AddHash(ch, "Material");
                else if (em is not null)
                    AddEmbedded(em.Name, null, em, "Embedded");
            }
        }

        return result;
    }

    private static string SanitizeStem(string name)
    {
        var stem = name;
        foreach (var c in Path.GetInvalidFileNameChars())
            stem = stem.Replace(c, '_');
        return string.IsNullOrWhiteSpace(stem) ? "texture" : stem;
    }

    public async Task<bool> ExportRelationPngAsync(ModelTextureRelation rel, string outputPath)
    {
        var maybe = await Task.Run(() => DecodeRelationFullRes(rel));
        if (maybe is not { } tx) return false;
        await Task.Run(() => Png.Write(outputPath, tx.Rgba, tx.Width, tx.Height));
        return true;
    }

    public async Task<int> ExportAllRelationsPngAsync(string outputDir)
    {
        var list = TextureRelations.Where(r => r.CanExport).ToList();
        if (list.Count == 0) return 0;

        return await Task.Run(() =>
        {
            Directory.CreateDirectory(outputDir);
            int exported = 0;
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in list)
            {
                if (DecodeRelationFullRes(rel) is not { } tx) continue;
                string baseName = $"{rel.Role.ToLowerInvariant()}_{rel.SafeFileStem}";
                string candidate = baseName;
                int suffix = 2;
                while (!usedNames.Add(candidate))
                    candidate = $"{baseName}_{suffix++}";
                Png.Write(Path.Combine(outputDir, candidate + ".png"), tx.Rgba, tx.Width, tx.Height);
                exported++;
            }
            return exported;
        });
    }

    private static DecodedTexture? DecodeRelationFullRes(ModelTextureRelation rel)
    {
        try
        {
            if (rel.Store is { } store && rel.Texture is { Decodable: true } tex)
                return TtpfDecoder.Decode(store, tex);
            if (rel.EmbeddedSource is { } em)
                return em.Decode();
            return rel.EmbeddedDecoded;
        }
        catch
        {
            return null;
        }
    }

    private void UpdateStats(PreviewViewModel? preview)
    {
        if (preview?.Meshes is not { Count: > 0 } meshes)
        {
            MeshStats = "No displayable meshes";
            TextureStats = string.Empty;
            return;
        }

        long verts = meshes.Sum(m => (long)m.Positions.Count);
        long tris = meshes.Sum(m => (long)m.Indices.Count / 3);
        int textured = meshes.Count(m => m.Texture is not null);
        int materials = meshes.Select(m => m.Shader).Distinct().Count();
        MeshStats = $"{meshes.Count:N0} meshes · {verts:N0} verts · {tris:N0} tris";
        TextureStats = $"{textured:N0} textured · {materials:N0} materials";
    }

    partial void OnSelectedGeometryChanged(string value)
    {
        if (_suppressGeometry || Preview is not { } preview)
            return;

        int index = GeometryOptions.IndexOf(value);
        if (index < 0) return;
        preview.ShowMeshLayer(index - 1);
    }

    [RelayCommand]
    public void Close()
    {
        _generation++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        var preview = Preview;
        Preview = null;
        preview?.Dispose();
        IsOpen = false;
        IsLoading = false;
        Title = "No model selected";
        MeshStats = "No model loaded";
        TextureStats = string.Empty;
        ArchiveInfo = string.Empty;
        GeometryOptions.Clear();
        GeometryOptions.Add("All");
        _suppressGeometry = true;
        SelectedGeometry = "All";
        _suppressGeometry = false;
        OnPropertyChanged(nameof(HasGeometrySelector));
        OnPropertyChanged(nameof(HasLayers));
        OnPropertyChanged(nameof(LayersButtonText));
        ClearRelations();
    }

    public void ToggleFavorite()
    {
        if (Preview is not { CanFavorite: true } preview)
            return;
        if (preview.IsFavorite)
            preview.RemoveFavorite();
        else
            preview.SetFavorite(preview.CurrentOriginalName);
    }

    partial void OnPreviewChanged(PreviewViewModel? oldValue, PreviewViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnPreviewPropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnPreviewPropertyChanged;
        RaiseFavoriteProperties();
    }

    private void OnPreviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewViewModel.Meshes))
        {
            UpdateStats(sender as PreviewViewModel);
            return;
        }

        if (e.PropertyName is nameof(PreviewViewModel.IsFavorite)
            or nameof(PreviewViewModel.FavoriteGlyph)
            or nameof(PreviewViewModel.FavoriteTip)
            or nameof(PreviewViewModel.CanFavorite))
            RaiseFavoriteProperties();
    }

    private void RaiseFavoriteProperties()
    {
        OnPropertyChanged(nameof(CanFavorite));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteGlyph));
        OnPropertyChanged(nameof(FavoriteTip));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        foreach (var r in TextureRelations)
            r.Dispose();
        TextureRelations.Clear();
        var preview = Preview;
        Preview = null;
        preview?.Dispose();
    }
}
