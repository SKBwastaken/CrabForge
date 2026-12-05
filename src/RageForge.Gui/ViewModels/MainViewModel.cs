/* RAGEFORGE - Main View Model */

using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Audio;
using RageForge.Core.Carve;
using RageForge.Core.Imaging;
using RageForge.Core.Index;
using RageForge.Core.Model;
using RageForge.Core.Ttpf;
using RageForge.Gui.Imaging;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private const int MaxRows = 50000;
    private const int MaxAudioRows = 200000;

    private static readonly string SettingsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "lastfolder.txt");

    private static readonly string ThemePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "theme.txt");

    private static readonly string ViewModePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "viewmode.txt");

    private static readonly string PreviewSizePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "previewsize.txt");

    private bool _hasExplicitViewMode;

    private readonly Stack<TreeNode> _back = new();
    private readonly Stack<TreeNode> _forward = new();
    private readonly TreeNode _favoritesRoot = new() { Kind = NodeKind.FavoritesRoot, Name = "Favorites" };
    private readonly TreeNode _categoriesRoot = new() { Kind = NodeKind.CategoriesRoot, Name = "Categories" };
    private readonly TreeNode _archivesRoot = new() { Kind = NodeKind.ArchivesRoot, Name = "Files" };

    private Dictionary<AssetCategory, List<IndexEntry>> _byCategory = [];
    private Dictionary<(string, AssetCategory), List<IndexEntry>> _byArchive = [];
    private List<IndexEntry> _all = [];
    private readonly List<TreeNode> _archiveNodes = [];
    private Dictionary<string, TreeNode> _folderDirs = new(StringComparer.OrdinalIgnoreCase);
    private List<TtpfStore> _stores = [];
    private Task<TextureCatalog>? _catalogTask;
    private string? _catalogRoot;
    private CancellationTokenSource? _rowsCts;
    private CancellationTokenSource? _indexCts;
    private bool _navigating;
    private bool _silentSearch;
    private uint _pendingSongStreamId;
    private RadioQueueItem? _pendingRadioItem;
    private RadioStationTrack? _pendingStationTrack;
    private bool _radioAutoPlaySaved;
    private bool _radioSavedAutoPlay;

    public MainViewModel()
    {
        Roots = [_categoriesRoot, _archivesRoot];
        World = new WorldViewModel(() => FolderPath, () => _all, ModelEntries, GetCatalogAsync, s => Status = s);
        Peds = new PedsViewModel(() => FolderPath, () => _all, GetCatalogAsync, s => Status = s);
        Models = new ModelsViewModel(() => _all, AnnotateFavorite, s => Status = s);
        Textures = new TexturesViewModel(() => FolderPath, () => _all, () => _stores, AnnotateFavorite, s => Status = s);
        Videos = new VideoLibraryViewModel(() => _all, FavoritesStore, TagVisibility);
        AudioLibrary = new AudioLibraryViewModel(FavoritesStore, () => FolderPath, () => _all, s => Status = s);
        Radio = new RadioViewModel(FavoritesStore, () => FolderPath, () => _all, s => Status = s, RadioCatalogStore.Get());
        Favorites = new FavoritesViewModel(FavoritesStore, () => FolderPath, () => _all, () => _stores);
        AudioPreview = new AudioPreviewViewModel(() => FolderPath, FavoritesStore, s => Status = s);
        ModelPreview = new ModelPreviewViewModel(() => FolderPath, GetCatalogAsync, ModelEntries, FavoritesStore);
        ModelPreview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ModelPreviewViewModel.IsOpen) or nameof(ModelPreviewViewModel.ShowRelations) or nameof(ModelPreviewViewModel.CurrentRow))
                HoveredRelation = null;
            if (e.PropertyName != nameof(ModelPreviewViewModel.IsOpen)) return;
            OnPropertyChanged(nameof(ShowModelPreviewPane));
            OnPropertyChanged(nameof(ShowPreviewPane));
        };
        AudioPreview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioPreviewViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(ShowAudioPreviewPane));
                OnPropertyChanged(nameof(ShowPreviewPane));
                if (AudioPreview.IsOpen)
                    ModelPreview.Close();
                if (!AudioPreview.IsOpen && Radio.IsRadioPlaying)
                    Radio.StopRadio();
            }
            else if (e.PropertyName == nameof(AudioPreviewViewModel.IsLoading)
                && !AudioPreview.IsLoading)
            {
                if (TryStartPendingRadioItem())
                    return;
                if (_pendingStationTrack is { } pendingStation)
                {
                    SelectPreviewStationTrack(pendingStation);
                    _pendingStationTrack = null;
                    return;
                }
                if (IsRadioMode && _pendingSongStreamId != 0)
                {
                    SelectPreviewSongTrack(_pendingSongStreamId);
                    _pendingSongStreamId = 0;
                }
            }
        };
        Videos.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VideoLibraryViewModel.SelectedItem)
                && IsVideoMode
                && Videos.SelectedItem is { } vitem)
            {
                UpdatePreviewForRow(vitem.Row);
            }
        };
        AudioLibrary.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioLibraryViewModel.SelectedItem)
                && IsAudioMode
                && AudioLibrary.SelectedItem is { } item)
            {
                UpdatePreviewForRow(item.Row);
            }
        };
        Models.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModelsViewModel.SelectedItem)
                && IsModelsMode
                && Models.SelectedItem is { } item)
                UpdatePreviewForRow(item);
        };
        Favorites.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FavoritesViewModel.SelectedItem)
                && IsFavoritesMode
                && Favorites.SelectedItem is { Entry: { } entry } item
                && ModelsViewModel.IsModelCategory(entry.Category))
                UpdatePreviewForRow(item);
        };
        Radio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RadioViewModel.SelectedBank)
                && IsRadioMode
                && Radio.SelectedBank is { } bank)
            {
                if (Radio.IsRadioPlaying)
                    Radio.StopRadio();
                _pendingSongStreamId = 0;
                UpdatePreviewForRow(bank.Row);
            }
            else if (e.PropertyName == nameof(RadioViewModel.SelectedSong)
                && IsRadioMode
                && Radio.SelectedSong is { } song
                && song.BankRow is { } row)
            {
                if (Radio.IsRadioPlaying)
                    Radio.StopRadio();
                _pendingSongStreamId = song.StreamId;
                UpdatePreviewForRow(row);
            }
            else if (e.PropertyName == nameof(RadioViewModel.SelectedStationTrack)
                && IsRadioMode
                && Radio.SelectedStationTrack is { BankRow: { } stationRow } stationTrack)
            {
                if (Radio.IsRadioPlaying)
                    Radio.StopRadio();
                _pendingStationTrack = stationTrack;
                UpdatePreviewForRow(stationRow);
            }
        };
        Radio.PlaybackRequested += PlayRadioQueueItem;
        Radio.StopPlaybackRequested += StopRadioPlayback;
        Radio.SimulationStarted += AudioPreview.Stop;
        Radio.SetSimulationVolume(AudioPreview.VolumePercent, AudioPreview.IsMuted);
        Radio.SimulationVolumeChanged += (vol, muted) =>
        {
            if (Math.Abs(AudioPreview.VolumePercent - vol) > 0.1)
                AudioPreview.VolumePercent = vol;
            if (AudioPreview.IsMuted != muted)
                AudioPreview.IsMuted = muted;
        };
        AudioPreview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AudioPreviewViewModel.VolumePercent) or nameof(AudioPreviewViewModel.IsMuted))
                Radio.SetSimulationVolume(AudioPreview.VolumePercent, AudioPreview.IsMuted);
        };
        Radio.SongsLoaded += AudioPreview.RefreshTrackLabels;
        AudioPreview.TrackEnded += Radio.NotifyTrackEnded;
        AudioPreview.UserStopped += () =>
        {
            if (Radio.IsRadioPlaying)
                Radio.StopRadio();
        };
        AudioPreview.TrackLabeler = streamId =>
            Radio.FindSongByStreamId(streamId) is { } song
                ? new AudioTrackLabel(song.DisplayName, song.Artist)
                : null;
        _favoritesRoot.Count = FavoritesStore.Count;
        FavoritesStore.Changed += OnFavoritesChanged;
        TagVisibility.Changed += OnTagVisibilityChanged;
        try
        {
            if (File.Exists(SettingsPath))
                _folderPath = File.ReadAllText(SettingsPath).Trim();
            _isDark = !File.Exists(ThemePath) || !string.Equals(File.ReadAllText(ThemePath).Trim(), "light", StringComparison.OrdinalIgnoreCase);
            if (File.Exists(ViewModePath))
            {
                var vmMode = File.ReadAllText(ViewModePath).Trim();
                if (vmMode is "gallery" or "list")
                {
                    _isGalleryView = vmMode == "gallery";
                    _hasExplicitViewMode = true;
                }
            }
            if (File.Exists(PreviewSizePath)
                && double.TryParse(File.ReadAllText(PreviewSizePath).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ps))
            {
                _hoverPreviewSize = Math.Clamp(ps, 120, 420);
            }
        }
        catch (IOException)
        {
        }
        var cols = ColumnLayoutStore.Load();
        _autoFitColumns = cols.AutoFit;
        _showNumberColumn = cols.ShowNumber;
        _showTypeColumn = cols.ShowType;
        _showSizeColumn = cols.ShowSize;
        _showLocationColumn = cols.ShowLocation;
        _numberColumnWidth = cols.NumberWidth;
        _nameColumnWidth = cols.NameWidth;
        _typeColumnWidth = cols.TypeWidth;
        _sizeColumnWidth = cols.SizeWidth;
        _locationColumnWidth = cols.LocationWidth;
        _radioAutoFitColumns = cols.RadioAutoFit;
        _radioShowNumberColumn = cols.RadioShowNumber;
        _radioShowTitleColumn = cols.RadioShowTitle;
        _radioShowArtistColumn = cols.RadioShowArtist;
        _radioShowKindColumn = cols.RadioShowKind;
        _radioShowDurationColumn = cols.RadioShowDuration;
        _radioShowSizeColumn = cols.RadioShowSize;
        _radioShowArchiveColumn = cols.RadioShowArchive;
        _radioNumberColumnWidth = cols.RadioNumberWidth;
        _radioTitleColumnWidth = cols.RadioTitleWidth;
        _radioArtistColumnWidth = cols.RadioArtistWidth;
        _radioKindColumnWidth = cols.RadioKindWidth;
        _radioDurationColumnWidth = cols.RadioDurationWidth;
        _radioSizeColumnWidth = cols.RadioSizeWidth;
        _radioArchiveColumnWidth = cols.RadioArchiveWidth;
        _favoritesAutoFitColumns = cols.FavoritesAutoFit;
        _favoritesShowNameColumn = cols.FavoritesShowName;
        _favoritesShowTypeColumn = cols.FavoritesShowType;
        _favoritesShowSizeColumn = cols.FavoritesShowSize;
        _favoritesShowLocationColumn = cols.FavoritesShowLocation;
        _favoritesNameColumnWidth = cols.FavoritesNameWidth;
        _favoritesTypeColumnWidth = cols.FavoritesTypeWidth;
        _favoritesSizeColumnWidth = cols.FavoritesSizeWidth;
        _favoritesLocationColumnWidth = cols.FavoritesLocationWidth;
        _modelsShowTypeColumn = cols.ModelsShowType;
        _modelsShowSizeColumn = cols.ModelsShowSize;
        _modelsShowArchiveColumn = cols.ModelsShowArchive;
        _modelsNameColumnWidth = cols.ModelsNameWidth;
        _modelsTypeColumnWidth = cols.ModelsTypeWidth;
        _modelsSizeColumnWidth = cols.ModelsSizeWidth;
        _modelsArchiveColumnWidth = cols.ModelsArchiveWidth;
        _texturesShowFormatColumn = cols.TexturesShowFormat;
        _texturesShowSizeColumn = cols.TexturesShowSize;
        _texturesShowLocationColumn = cols.TexturesShowLocation;
        _texturesNameColumnWidth = cols.TexturesNameWidth;
        _texturesFormatColumnWidth = cols.TexturesFormatWidth;
        _texturesSizeColumnWidth = cols.TexturesSizeWidth;
        _texturesLocationColumnWidth = cols.TexturesLocationWidth;
        _texturesPreviewPaneWidth = cols.TexturesPreviewWidth;
        _audioShowGroupColumn = cols.AudioShowGroup;
        _audioShowTracksColumn = cols.AudioShowTracks;
        _audioShowLengthColumn = cols.AudioShowLength;
        _audioShowFormatColumn = cols.AudioShowFormat;
        _audioShowSizeColumn = cols.AudioShowSize;
        _audioShowArchiveColumn = cols.AudioShowArchive;
        _audioNameColumnWidth = cols.AudioNameWidth;
        _audioGroupColumnWidth = cols.AudioGroupWidth;
        _audioTracksColumnWidth = cols.AudioTracksWidth;
        _audioLengthColumnWidth = cols.AudioLengthWidth;
        _audioFormatColumnWidth = cols.AudioFormatWidth;
        _audioSizeColumnWidth = cols.AudioSizeWidth;
        _audioArchiveColumnWidth = cols.AudioArchiveWidth;
        _radioBankShowTypeColumn = cols.RadioBankShowType;
        _radioBankShowTracksColumn = cols.RadioBankShowTracks;
        _radioBankShowLengthColumn = cols.RadioBankShowLength;
        _radioBankShowSizeColumn = cols.RadioBankShowSize;
        _radioBankShowArchiveColumn = cols.RadioBankShowArchive;
        _radioBankNameColumnWidth = cols.RadioBankNameWidth;
        _radioBankTypeColumnWidth = cols.RadioBankTypeWidth;
        _radioBankTracksColumnWidth = cols.RadioBankTracksWidth;
        _radioBankLengthColumnWidth = cols.RadioBankLengthWidth;
        _radioBankSizeColumnWidth = cols.RadioBankSizeWidth;
        _radioBankArchiveColumnWidth = cols.RadioBankArchiveWidth;
        _radioSongShowArtistColumn = cols.RadioSongShowArtist;
        _radioSongShowDurationColumn = cols.RadioSongShowDuration;
        _radioSongShowSizeColumn = cols.RadioSongShowSize;
        _radioSongShowArchiveColumn = cols.RadioSongShowArchive;
        _radioSongNameColumnWidth = cols.RadioSongNameWidth;
        _radioSongArtistColumnWidth = cols.RadioSongArtistWidth;
        _radioSongDurationColumnWidth = cols.RadioSongDurationWidth;
        _radioSongSizeColumnWidth = cols.RadioSongSizeWidth;
        _radioSongArchiveColumnWidth = cols.RadioSongArchiveWidth;
        ApplyTheme(_isDark);
    }

    public FavoritesStore FavoritesStore { get; } = new();

    public TagVisibilitySettings TagVisibility { get; } = TagVisibilitySettings.Shared;

    public ObservableCollection<TreeNode> Roots { get; }

    public WorldViewModel World { get; }

    public PedsViewModel Peds { get; }

    public ModelsViewModel Models { get; }

    public TexturesViewModel Textures { get; }

    public VideoLibraryViewModel Videos { get; }

    public AudioLibraryViewModel AudioLibrary { get; }

    public RadioViewModel Radio { get; }

    public FavoritesViewModel Favorites { get; }

    public AudioPreviewViewModel AudioPreview { get; }

    public ModelPreviewViewModel ModelPreview { get; }

    private int _lastModelsSubTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(IsModelsSection), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isWorldMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(IsModelsSection), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isPedsMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(IsModelsSection), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isModelsMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isTexturesMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isVideoMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isAudioMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isRadioMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExplorerMode), nameof(ShowAudioPreviewPane), nameof(ShowModelPreviewPane), nameof(ShowPreviewPane))]
    private bool _isFavoritesMode;

    public bool ShowAudioPreviewPane => AudioPreview.IsOpen && (IsExplorerMode || IsVideoMode || IsAudioMode || IsRadioMode);
    public bool ShowModelPreviewPane => ModelPreview.IsOpen && (IsExplorerMode || IsModelsMode || IsFavoritesMode);
    public bool ShowPreviewPane => ShowAudioPreviewPane || ShowModelPreviewPane;

    public bool IsModelsSection
    {
        get => IsModelsMode || IsWorldMode || IsPedsMode;
        set
        {
            if (!value)
            {
                OnPropertyChanged(nameof(IsModelsSection));
                return;
            }
            if (IsModelsSection) return;
            switch (_lastModelsSubTab)
            {
                case 1: IsWorldMode = true; break;
                case 2: IsPedsMode = true; break;
                default: IsModelsMode = true; break;
            }
        }
    }

    public bool IsExplorerMode
    {
        get => !IsWorldMode && !IsPedsMode && !IsModelsMode && !IsTexturesMode && !IsVideoMode && !IsAudioMode && !IsRadioMode && !IsFavoritesMode;
        set
        {
            if (!value)
            {
                OnPropertyChanged(nameof(IsExplorerMode));
                return;
            }
            IsWorldMode = false;
            IsPedsMode = false;
            IsModelsMode = false;
            IsTexturesMode = false;
            IsVideoMode = false;
            IsAudioMode = false;
            IsRadioMode = false;
            IsFavoritesMode = false;
            NotifyPreviewPaneVisibility();
        }
    }

    private void NotifyPreviewPaneVisibility()
    {
        OnPropertyChanged(nameof(ShowAudioPreviewPane));
        OnPropertyChanged(nameof(ShowModelPreviewPane));
        OnPropertyChanged(nameof(ShowPreviewPane));
    }

    partial void OnIsWorldModeChanged(bool value)
    {
        if (!value) return;
        _lastModelsSubTab = 1;
        IsPedsMode = false;
        IsModelsMode = false;
        IsTexturesMode = false;
        IsVideoMode = false;
        IsAudioMode = false;
        IsRadioMode = false;
        IsFavoritesMode = false;
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsPedsModeChanged(bool value)
    {
        if (!value) return;
        _lastModelsSubTab = 2;
        IsWorldMode = false;
        IsModelsMode = false;
        IsTexturesMode = false;
        IsVideoMode = false;
        IsAudioMode = false;
        IsRadioMode = false;
        IsFavoritesMode = false;
        Peds.Activate();
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsModelsModeChanged(bool value)
    {
        if (!value) return;
        _lastModelsSubTab = 0;
        IsWorldMode = false;
        IsPedsMode = false;
        IsTexturesMode = false;
        IsVideoMode = false;
        IsAudioMode = false;
        IsRadioMode = false;
        IsFavoritesMode = false;
        Models.Activate();
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsTexturesModeChanged(bool value)
    {
        if (!value) return;
        IsWorldMode = false;
        IsPedsMode = false;
        IsModelsMode = false;
        IsVideoMode = false;
        IsAudioMode = false;
        IsRadioMode = false;
        IsFavoritesMode = false;
        Textures.Activate();
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsVideoModeChanged(bool value)
    {
        if (!value) return;
        IsWorldMode = false;
        IsPedsMode = false;
        IsModelsMode = false;
        IsTexturesMode = false;
        IsAudioMode = false;
        IsRadioMode = false;
        IsFavoritesMode = false;
        Videos.Activate();
        if (Videos.SelectedItem is { } vitem)
            AudioPreview.LoadRow(vitem.Row);
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsAudioModeChanged(bool value)
    {
        if (!value) return;
        IsWorldMode = false;
        IsPedsMode = false;
        IsModelsMode = false;
        IsTexturesMode = false;
        IsVideoMode = false;
        IsRadioMode = false;
        IsFavoritesMode = false;
        AudioLibrary.Activate();
        if (AudioLibrary.SelectedItem is { } item)
            AudioPreview.LoadRow(item.Row);
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsRadioModeChanged(bool value)
    {
        if (!value)
        {
            if (Radio.IsRadioPlaying)
                Radio.StopRadio();
            return;
        }
        IsWorldMode = false;
        IsPedsMode = false;
        IsModelsMode = false;
        IsTexturesMode = false;
        IsVideoMode = false;
        IsAudioMode = false;
        IsFavoritesMode = false;
        Radio.Activate();
        if (Radio.SelectedBank is { } bank)
            AudioPreview.LoadRow(bank.Row);
        NotifyPreviewPaneVisibility();
    }

    partial void OnIsFavoritesModeChanged(bool value)
    {
        if (!value) return;
        IsWorldMode = false;
        IsPedsMode = false;
        IsModelsMode = false;
        IsTexturesMode = false;
        IsVideoMode = false;
        IsAudioMode = false;
        IsRadioMode = false;
        Favorites.Refresh();
        NotifyPreviewPaneVisibility();
    }

    private void SelectPreviewSongTrack(uint streamId)
    {
        var track = AudioPreview.Tracks.FirstOrDefault(t => t.Audio.StreamId == streamId);
        if (track is null
            && Radio.SelectedSong is { StreamIndex: >= 0 } song
            && song.StreamIndex < AudioPreview.Tracks.Count)
        {
            track = AudioPreview.Tracks[song.StreamIndex];
        }
        if (track is not null)
            AudioPreview.SelectedTrack = track;
    }

    private void SelectPreviewStationTrack(RadioStationTrack stationTrack)
    {
        var track = stationTrack.StreamId == 0
            ? null
            : AudioPreview.Tracks.FirstOrDefault(t => t.Audio.StreamId == stationTrack.StreamId);
        if (track is null
            && stationTrack.StreamIndex >= 0
            && stationTrack.StreamIndex < AudioPreview.Tracks.Count)
        {
            track = AudioPreview.Tracks[stationTrack.StreamIndex];
        }
        if (track is null && AudioPreview.Tracks.Count > 0)
            track = AudioPreview.Tracks[0];
        if (track is not null)
            AudioPreview.SelectedTrack = track;
    }

    private void PlayRadioQueueItem(RadioQueueItem item)
    {
        if (!_radioAutoPlaySaved)
        {
            _radioSavedAutoPlay = AudioPreview.AutoPlay;
            _radioAutoPlaySaved = true;
        }
        AudioPreview.AutoPlay = false;
        _pendingRadioItem = item;
        AudioPreview.LoadRow(item.Row);
        if (!AudioPreview.IsLoading)
            TryStartPendingRadioItem();
    }

    private bool TryStartPendingRadioItem()
    {
        if (_pendingRadioItem is not { } item)
            return false;
        _pendingRadioItem = null;

        var track = item.StreamId == 0
            ? null
            : AudioPreview.Tracks.FirstOrDefault(t => t.Audio.StreamId == item.StreamId);
        if (track is null && item.StreamIndex >= 0 && item.StreamIndex < AudioPreview.Tracks.Count)
            track = AudioPreview.Tracks[item.StreamIndex];
        if (track is null && item.StreamId == 0 && AudioPreview.Tracks.Count > 0)
            track = AudioPreview.Tracks[0];
        if (track is null)
        {
            Radio.NotifyPlaybackUnavailable();
            return true;
        }

        AudioPreview.SelectedTrack = track;
        AudioPreview.Play();
        return true;
    }

    private void StopRadioPlayback()
    {
        _pendingRadioItem = null;
        _pendingStationTrack = null;
        _pendingSongStreamId = 0;
        AudioPreview.Stop();
        if (_radioAutoPlaySaved)
        {
            AudioPreview.AutoPlay = _radioSavedAutoPlay;
            _radioAutoPlaySaved = false;
        }
    }

    private bool _suppressFavoritesRefresh;

    private void OnFavoritesChanged()
    {
        if (_suppressFavoritesRefresh) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _favoritesRoot.Count = FavoritesStore.Count;
            ApplyNotesToTree();
            Favorites.Refresh();
            AudioLibrary.RefreshTagsInPlace();
            Radio.RefreshTagsInPlace();
            Models.RefreshAnnotations();
            Textures.RefreshAnnotations();
            if (IsExplorerMode)
                Refresh();
        });
    }

    private void OnTagVisibilityChanged()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ApplyNotesToTree();
            Favorites.Refresh();
            AudioLibrary.RefreshTagsInPlace();
            Radio.RefreshTagsInPlace();
            Models.RefreshAnnotations();
            Textures.RefreshAnnotations();
            if (IsExplorerMode)
                Refresh();
        });
    }

    public void ApplyNotesToTree()
    {
        bool showNotes = TagVisibility.ShowCustomNames && TagVisibility.IsCategoryEnabled(TagVisibilitySettings.FoldersCategoryKey);
        foreach (var root in Roots)
            ApplyNotesRecursive(root, showNotes);
    }

    private void ApplyNotesRecursive(TreeNode node, bool showNotes)
    {
        node.Note = showNotes ? FavoritesStore.GetNote(node.Path) : null;
        foreach (var child in node.Children)
            ApplyNotesRecursive(child, showNotes);
    }

    public void SetNodeNote(TreeNode node, string? note)
    {
        FavoritesStore.SetNote(node.Path, note);
        node.Note = FavoritesStore.GetNote(node.Path);
        Status = string.IsNullOrWhiteSpace(note) ? $"Cleared note for {node.Name}" : $"Saved note for {node.Name}";
    }

    public void OpenWorldByName(string name)
    {
        if (name == "*")
        {
            IsWorldMode = true;
            World.LoadWorldCommand.Execute(null);
            return;
        }
        var hit = _all.FirstOrDefault(e => e.Tag is "it" or "mp" && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hit is null)
        {
            Status = $"'{name}' is not an indexed place.";
            return;
        }
        IsWorldMode = true;
        _ = World.LoadAsync(hit);
    }

    public void OpenInWorld(RowItem? row)
    {
        if (row?.Entry is not { Tag: "it" or "mp" } e)
        {
            Status = "Open in World works on interiors and map placements.";
            return;
        }
        IsWorldMode = true;
        _ = World.LoadAsync(e);
    }

    public event Action<PreviewViewModel>? ViewerRequested;
    public event Action? FirstLaunchPromptRequested;
    public event Action<int>? IndexScanPromptRequested;

    [ObservableProperty] private string _folderPath = string.Empty;
    [ObservableProperty] private string _status = "Ready.";
    [ObservableProperty] private string _itemsText = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private TreeNode? _currentNode;
    [ObservableProperty] private TreeNode? _selectedTreeNode;
    [ObservableProperty] private ObservableCollection<RowItem> _rows = [];
    [ObservableProperty] private ObservableCollection<GalleryRow> _galleryRows = [];
    [ObservableProperty] private int _galleryColumns = 6;
    [ObservableProperty] private RowItem? _selectedRow;

    private const string AllExtensionsKey = "";
    private List<RowItem> _unfilteredRows = [];
    private int _unfilteredTotal;
    private string _selectedExtensionFilter = AllExtensionsKey;

    [ObservableProperty] private ObservableCollection<ExtensionFilterChip> _extensionFilters = [];
    [ObservableProperty] private bool _hasExtensionFilters;
    [ObservableProperty] private bool _hasOverflowExtensionFilters;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtensionFiltersMaxHeight), nameof(ExtensionFiltersToggleText))]
    private bool _extensionFiltersExpanded;

    public double ExtensionFiltersMaxHeight => ExtensionFiltersExpanded ? 240 : 28;
    public string ExtensionFiltersToggleText => ExtensionFiltersExpanded ? "Less ▴" : "More ▾";

    partial void OnExtensionFiltersChanged(ObservableCollection<ExtensionFilterChip> value)
    {
        HasOverflowExtensionFilters = value.Count > 6;
        if (!HasOverflowExtensionFilters) ExtensionFiltersExpanded = false;
    }

    partial void OnRowsChanged(ObservableCollection<RowItem> value) => RebuildGalleryRows();
    partial void OnGalleryColumnsChanged(int value) => RebuildGalleryRows();

    partial void OnSelectedRowChanged(RowItem? oldValue, RowItem? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        UpdatePreviewForRow(newValue);
    }

    private void UpdatePreviewForRow(RowItem? row)
    {
        if (row?.Entry is { } entry && ModelPreviewViewModel.IsPreviewable3D(entry.Category))
        {
            ModelPreview.Load(row);
            if (AudioPreview.IsOpen)
                AudioPreview.Close();
            return;
        }

        if (row?.Entry?.Kind is not (ResourceKind.Audio or ResourceKind.Video))
            return;

        AudioPreview.LoadRow(row);
        if (ModelPreview.IsOpen)
            ModelPreview.Close();
    }

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _sortColumn = "Name";
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private bool _isDark = true;

    [ObservableProperty] private bool _autoFitColumns;
    [ObservableProperty] private bool _showNumberColumn = true;
    [ObservableProperty] private bool _showTypeColumn = true;
    [ObservableProperty] private bool _showSizeColumn = true;
    [ObservableProperty] private bool _showLocationColumn = true;
    [ObservableProperty] private double _numberColumnWidth = 48;
    [ObservableProperty] private double _nameColumnWidth = 340;
    [ObservableProperty] private double _typeColumnWidth = 140;
    [ObservableProperty] private double _sizeColumnWidth = 85;
    [ObservableProperty] private double _locationColumnWidth = 180;

    [ObservableProperty] private bool _radioAutoFitColumns;
    [ObservableProperty] private bool _radioShowNumberColumn = true;
    [ObservableProperty] private bool _radioShowTitleColumn = true;
    [ObservableProperty] private bool _radioShowArtistColumn = true;
    [ObservableProperty] private bool _radioShowKindColumn = true;
    [ObservableProperty] private bool _radioShowDurationColumn = true;
    [ObservableProperty] private bool _radioShowSizeColumn = true;
    [ObservableProperty] private bool _radioShowArchiveColumn = true;
    [ObservableProperty] private double _radioNumberColumnWidth = 40;
    [ObservableProperty] private double _radioTitleColumnWidth = 280;
    [ObservableProperty] private double _radioArtistColumnWidth = 170;
    [ObservableProperty] private double _radioKindColumnWidth = 68;
    [ObservableProperty] private double _radioDurationColumnWidth = 70;
    [ObservableProperty] private double _radioSizeColumnWidth = 82;
    [ObservableProperty] private double _radioArchiveColumnWidth = 155;

    [ObservableProperty] private bool _favoritesAutoFitColumns;
    [ObservableProperty] private bool _favoritesShowNameColumn = true;
    [ObservableProperty] private bool _favoritesShowTypeColumn = true;
    [ObservableProperty] private bool _favoritesShowSizeColumn = true;
    [ObservableProperty] private bool _favoritesShowLocationColumn = true;
    [ObservableProperty] private double _favoritesNameColumnWidth = 320;
    [ObservableProperty] private double _favoritesTypeColumnWidth = 140;
    [ObservableProperty] private double _favoritesSizeColumnWidth = 85;
    [ObservableProperty] private double _favoritesLocationColumnWidth = 200;

    [ObservableProperty] private bool _modelsShowTypeColumn = true;
    [ObservableProperty] private bool _modelsShowSizeColumn = true;
    [ObservableProperty] private bool _modelsShowArchiveColumn = true;
    [ObservableProperty] private double _modelsNameColumnWidth = 240;
    [ObservableProperty] private double _modelsTypeColumnWidth = 110;
    [ObservableProperty] private double _modelsSizeColumnWidth = 82;
    [ObservableProperty] private double _modelsArchiveColumnWidth = 155;

    [ObservableProperty] private bool _texturesShowFormatColumn = true;
    [ObservableProperty] private bool _texturesShowSizeColumn = true;
    [ObservableProperty] private bool _texturesShowLocationColumn = true;
    [ObservableProperty] private double _texturesNameColumnWidth = 230;
    [ObservableProperty] private double _texturesFormatColumnWidth = 175;
    [ObservableProperty] private double _texturesSizeColumnWidth = 82;
    [ObservableProperty] private double _texturesLocationColumnWidth = 155;
    [ObservableProperty] private double _texturesPreviewPaneWidth = 360;

    [ObservableProperty] private bool _audioShowGroupColumn = true;
    [ObservableProperty] private bool _audioShowTracksColumn = true;
    [ObservableProperty] private bool _audioShowLengthColumn = true;
    [ObservableProperty] private bool _audioShowFormatColumn = true;
    [ObservableProperty] private bool _audioShowSizeColumn = true;
    [ObservableProperty] private bool _audioShowArchiveColumn = true;
    [ObservableProperty] private double _audioNameColumnWidth = 260;
    [ObservableProperty] private double _audioGroupColumnWidth = 145;
    [ObservableProperty] private double _audioTracksColumnWidth = 56;
    [ObservableProperty] private double _audioLengthColumnWidth = 64;
    [ObservableProperty] private double _audioFormatColumnWidth = 135;
    [ObservableProperty] private double _audioSizeColumnWidth = 82;
    [ObservableProperty] private double _audioArchiveColumnWidth = 160;

    [ObservableProperty] private bool _radioBankShowTypeColumn = true;
    [ObservableProperty] private bool _radioBankShowTracksColumn = true;
    [ObservableProperty] private bool _radioBankShowLengthColumn = true;
    [ObservableProperty] private bool _radioBankShowSizeColumn = true;
    [ObservableProperty] private bool _radioBankShowArchiveColumn = true;
    [ObservableProperty] private double _radioBankNameColumnWidth = 260;
    [ObservableProperty] private double _radioBankTypeColumnWidth = 115;
    [ObservableProperty] private double _radioBankTracksColumnWidth = 58;
    [ObservableProperty] private double _radioBankLengthColumnWidth = 64;
    [ObservableProperty] private double _radioBankSizeColumnWidth = 82;
    [ObservableProperty] private double _radioBankArchiveColumnWidth = 155;

    [ObservableProperty] private bool _radioSongShowArtistColumn = true;
    [ObservableProperty] private bool _radioSongShowDurationColumn = true;
    [ObservableProperty] private bool _radioSongShowSizeColumn = true;
    [ObservableProperty] private bool _radioSongShowArchiveColumn = true;
    [ObservableProperty] private double _radioSongNameColumnWidth = 260;
    [ObservableProperty] private double _radioSongArtistColumnWidth = 170;
    [ObservableProperty] private double _radioSongDurationColumnWidth = 70;
    [ObservableProperty] private double _radioSongSizeColumnWidth = 82;
    [ObservableProperty] private double _radioSongArchiveColumnWidth = 155;

    [ObservableProperty] private string _treeFilter = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    private bool _isGalleryView;

    public bool IsListView
    {
        get => !IsGalleryView;
        set => IsGalleryView = !value;
    }

    [ObservableProperty] private double _galleryTileSize = 148;
    [ObservableProperty] private bool _showAlphaGrid = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoverPreviewCardWidth), nameof(IsPreviewSmall), nameof(IsPreviewMedium), nameof(IsPreviewLarge), nameof(IsPreviewXLarge))]
    private double _hoverPreviewSize = 200;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHoverRelation))]
    private ModelTextureRelation? _hoveredRelation;

    public bool HasHoverRelation => HoveredRelation is not null;
    public double HoverPreviewCardWidth => HoverPreviewSize + 16;
    public bool IsPreviewSmall => Math.Abs(HoverPreviewSize - 140) < 1;
    public bool IsPreviewMedium => Math.Abs(HoverPreviewSize - 200) < 1;
    public bool IsPreviewLarge => Math.Abs(HoverPreviewSize - 280) < 1;
    public bool IsPreviewXLarge => Math.Abs(HoverPreviewSize - 360) < 1;

    [RelayCommand]
    private void SetHoverPreviewSize(string? sizeStr)
    {
        if (!double.TryParse(sizeStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var size))
            return;
        HoverPreviewSize = Math.Clamp(size, 120, 420);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreviewSizePath)!);
            File.WriteAllText(PreviewSizePath, HoverPreviewSize.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsAccentBlue), nameof(IsAccentCoral), nameof(IsAccentEmerald), nameof(IsAccentViolet),
        nameof(IsAccentAmber), nameof(IsAccentTeal), nameof(IsAccentPink), nameof(IsAccentCyan), nameof(IsAccentGaming))]
    private string _accentColorHex = App.LoadSavedAccentHex();

    public bool IsAccentBlue => AccentColorHex.Equals("#3B82F6", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentCoral => AccentColorHex.Equals("#EF4444", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentEmerald => AccentColorHex.Equals("#10B981", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentViolet => AccentColorHex.Equals("#8B5CF6", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentAmber => AccentColorHex.Equals("#F59E0B", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentTeal => AccentColorHex.Equals("#14B8A6", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentPink => AccentColorHex.Equals("#EC4899", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentCyan => AccentColorHex.Equals("#06B6D4", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentGaming => AccentColorHex.Equals(App.GamingAccentKey, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void SetAccentColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return;
        string trimmed = hex.Trim().ToUpperInvariant();
        if (trimmed != App.GamingAccentKey && !Avalonia.Media.Color.TryParse(trimmed, out _))
            return;
        AccentColorHex = trimmed;
        App.ApplyAccentColor(AccentColorHex, persist: true);
    }

    partial void OnIsGalleryViewChanged(bool value)
    {
        _hasExplicitViewMode = true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewModePath)!);
            File.WriteAllText(ViewModePath, value ? "gallery" : "list");
        }
        catch (IOException)
        {
        }
        RebuildGalleryRows();
    }

    private void RebuildGalleryRows()
    {
        if (!IsGalleryView || Rows.Count == 0)
        {
            if (GalleryRows.Count > 0)
                GalleryRows = [];
            return;
        }
        int cols = Math.Max(1, GalleryColumns);
        var list = new List<GalleryRow>((Rows.Count + cols - 1) / cols);
        for (int i = 0; i < Rows.Count; i += cols)
        {
            int count = Math.Min(cols, Rows.Count - i);
            var chunk = new RowItem[count];
            for (int j = 0; j < count; j++)
                chunk[j] = Rows[i + j];
            list.Add(new GalleryRow(chunk));
        }
        GalleryRows = new ObservableCollection<GalleryRow>(list);
    }

    [RelayCommand]
    private void SelectExtensionFilter(string? key)
    {
        var next = key ?? AllExtensionsKey;
        if (_selectedExtensionFilter == next) return;
        _selectedExtensionFilter = next;
        foreach (var chip in ExtensionFilters)
            chip.IsSelected = chip.Key == _selectedExtensionFilter;
        ApplyExtensionFilter();
    }

    private static string? ExtensionKeyOf(RowItem r)
    {
        if (r.IsFolder) return null;
        if (r.Texture is not null) return ".ttpf";
        if (r.Entry is { } e)
        {
            if (e.Tag is { Length: > 0 } tag)
                return "#" + tag.ToLowerInvariant();
            var ext = Path.GetExtension(r.Name);
            if (!string.IsNullOrEmpty(ext) && ext.Length <= 12)
                return ext.ToLowerInvariant();
            return e.Kind switch
            {
                ResourceKind.Audio => ".awc",
                ResourceKind.Video => ".bk2",
                ResourceKind.Png => ".png",
                ResourceKind.Dds => ".dds",
                ResourceKind.Xml => ".xml",
                ResourceKind.Text => ".txt",
                ResourceKind.Pso => ".pso",
                ResourceKind.Rbf => ".rbf",
                ResourceKind.Gfx => ".gfx",
                ResourceKind.Shader => ".psocache",
                ResourceKind.RageObj => ".rage",
                _ => ".bin",
            };
        }
        var fallback = Path.GetExtension(r.Name);
        return string.IsNullOrEmpty(fallback) ? null : fallback.ToLowerInvariant();
    }

    private void UpdateExtensionFilters()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool hasFolders = false;
        foreach (var r in _unfilteredRows)
        {
            if (r.IsFolder)
            {
                hasFolders = true;
                continue;
            }
            if (ExtensionKeyOf(r) is { } key)
                counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        if (counts.Count < 2 && !(counts.Count >= 1 && hasFolders))
        {
            _selectedExtensionFilter = AllExtensionsKey;
            if (ExtensionFilters.Count > 0)
                ExtensionFilters = [];
            HasExtensionFilters = false;
            return;
        }

        var top = counts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();

        if (_selectedExtensionFilter != AllExtensionsKey && !top.Any(kv => kv.Key == _selectedExtensionFilter))
            _selectedExtensionFilter = AllExtensionsKey;

        var chips = new List<ExtensionFilterChip>(top.Count + 1)
        {
            new()
            {
                Key = AllExtensionsKey,
                Label = "All",
                Count = _unfilteredRows.Count,
                IsSelected = _selectedExtensionFilter == AllExtensionsKey,
            },
        };
        foreach (var (ext, count) in top)
        {
            chips.Add(new ExtensionFilterChip
            {
                Key = ext,
                Label = ext,
                Count = count,
                IsSelected = _selectedExtensionFilter == ext,
            });
        }
        ExtensionFilters = new ObservableCollection<ExtensionFilterChip>(chips);
        HasExtensionFilters = true;
    }

    private void ApplyExtensionFilter()
    {
        List<RowItem> filtered;
        int displayTotal;
        if (_selectedExtensionFilter == AllExtensionsKey)
        {
            filtered = _unfilteredRows;
            displayTotal = _unfilteredTotal;
        }
        else
        {
            filtered = _unfilteredRows.Where(r => ExtensionKeyOf(r) == _selectedExtensionFilter).ToList();
            displayTotal = filtered.Count;
        }

        int num = 0;
        foreach (var r in filtered)
            if (!r.IsFolder) r.RowNumber = ++num;

        Thumbnails.ResetGeneration();
        Rows = new ObservableCollection<RowItem>(filtered);
        ItemsText = displayTotal > filtered.Count
            ? $"{displayTotal:N0} items ({filtered.Count:N0} shown, refine with search)"
            : $"{displayTotal:N0} items";
    }

    public ThumbnailService Thumbnails { get; } = new();

    [RelayCommand]
    private void SetGalleryView() => IsGalleryView = true;

    [RelayCommand]
    private void SetListView() => IsGalleryView = false;

    [RelayCommand]
    private void ExpandAllTree()
    {
        foreach (var root in Roots)
            SetExpandedRecursive(root, true);
    }

    [RelayCommand]
    private void CollapseAllTree()
    {
        foreach (var root in Roots)
            SetExpandedRecursive(root, false);
    }

    private static void SetExpandedRecursive(TreeNode node, bool expanded)
    {
        if (node.Children.Count > 0)
            node.IsExpanded = expanded;
        foreach (var child in node.Children)
            SetExpandedRecursive(child, expanded);
    }

    partial void OnTreeFilterChanged(string value)
    {
        var query = value.Trim();
        foreach (var root in Roots)
            ApplyTreeFilterRecursive(root, query, isRoot: true);
    }

    private static bool ApplyTreeFilterRecursive(TreeNode node, string query, bool isRoot)
    {
        if (query.Length == 0)
        {
            node.IsVisible = true;
            foreach (var child in node.Children)
                ApplyTreeFilterRecursive(child, query, isRoot: false);
            return true;
        }

        bool selfMatch = node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(node.Note) && node.Note.Contains(query, StringComparison.OrdinalIgnoreCase));
        bool childMatch = false;
        foreach (var child in node.Children)
        {
            if (ApplyTreeFilterRecursive(child, query, isRoot: false))
                childMatch = true;
        }
        node.IsVisible = isRoot || selfMatch || childMatch;
        if (childMatch && node.Children.Count > 0)
            node.IsExpanded = true;
        return selfMatch || childMatch;
    }

    partial void OnAutoFitColumnsChanged(bool value) => SaveColumnLayout();
    partial void OnShowNumberColumnChanged(bool value) => SaveColumnLayout();
    partial void OnShowTypeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnShowLocationColumnChanged(bool value) => SaveColumnLayout();
    partial void OnNumberColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnTypeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnLocationColumnWidthChanged(double value) => SaveColumnLayout();

    partial void OnRadioAutoFitColumnsChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowNumberColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowTitleColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowArtistColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowKindColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowDurationColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioShowArchiveColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioNumberColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioTitleColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioArtistColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioKindColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioDurationColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioArchiveColumnWidthChanged(double value) => SaveColumnLayout();

    partial void OnFavoritesAutoFitColumnsChanged(bool value) => SaveColumnLayout();
    partial void OnFavoritesShowNameColumnChanged(bool value) => SaveColumnLayout();
    partial void OnFavoritesShowTypeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnFavoritesShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnFavoritesShowLocationColumnChanged(bool value) => SaveColumnLayout();
    partial void OnFavoritesNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnFavoritesTypeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnFavoritesSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnFavoritesLocationColumnWidthChanged(double value) => SaveColumnLayout();

    partial void OnModelsShowTypeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnModelsShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnModelsShowArchiveColumnChanged(bool value) => SaveColumnLayout();
    partial void OnModelsNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnModelsTypeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnModelsSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnModelsArchiveColumnWidthChanged(double value) => SaveColumnLayout();

    partial void OnTexturesShowFormatColumnChanged(bool value) => SaveColumnLayout();
    partial void OnTexturesShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnTexturesShowLocationColumnChanged(bool value) => SaveColumnLayout();
    partial void OnTexturesNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnTexturesFormatColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnTexturesSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnTexturesLocationColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnTexturesPreviewPaneWidthChanged(double value) => SaveColumnLayout();

    partial void OnAudioShowGroupColumnChanged(bool value) => SaveColumnLayout();
    partial void OnAudioShowTracksColumnChanged(bool value) => SaveColumnLayout();
    partial void OnAudioShowLengthColumnChanged(bool value) => SaveColumnLayout();
    partial void OnAudioShowFormatColumnChanged(bool value) => SaveColumnLayout();
    partial void OnAudioShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnAudioShowArchiveColumnChanged(bool value) => SaveColumnLayout();
    partial void OnAudioNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnAudioGroupColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnAudioTracksColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnAudioLengthColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnAudioFormatColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnAudioSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnAudioArchiveColumnWidthChanged(double value) => SaveColumnLayout();

    partial void OnRadioBankShowTypeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioBankShowTracksColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioBankShowLengthColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioBankShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioBankShowArchiveColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioBankNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioBankTypeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioBankTracksColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioBankLengthColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioBankSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioBankArchiveColumnWidthChanged(double value) => SaveColumnLayout();

    partial void OnRadioSongShowArtistColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioSongShowDurationColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioSongShowSizeColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioSongShowArchiveColumnChanged(bool value) => SaveColumnLayout();
    partial void OnRadioSongNameColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioSongArtistColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioSongDurationColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioSongSizeColumnWidthChanged(double value) => SaveColumnLayout();
    partial void OnRadioSongArchiveColumnWidthChanged(double value) => SaveColumnLayout();

    [RelayCommand]
    private void ResetColumns()
    {
        AutoFitColumns = false;
        ShowNumberColumn = true;
        ShowTypeColumn = true;
        ShowSizeColumn = true;
        ShowLocationColumn = true;
        NumberColumnWidth = 48;
        NameColumnWidth = 340;
        TypeColumnWidth = 140;
        SizeColumnWidth = 85;
        LocationColumnWidth = 180;
        RadioAutoFitColumns = false;
        RadioShowNumberColumn = true;
        RadioShowTitleColumn = true;
        RadioShowArtistColumn = true;
        RadioShowKindColumn = true;
        RadioShowDurationColumn = true;
        RadioShowSizeColumn = true;
        RadioShowArchiveColumn = true;
        RadioNumberColumnWidth = 40;
        RadioTitleColumnWidth = 280;
        RadioArtistColumnWidth = 170;
        RadioKindColumnWidth = 68;
        RadioDurationColumnWidth = 70;
        RadioSizeColumnWidth = 82;
        RadioArchiveColumnWidth = 155;
        FavoritesAutoFitColumns = false;
        FavoritesShowNameColumn = true;
        FavoritesShowTypeColumn = true;
        FavoritesShowSizeColumn = true;
        FavoritesShowLocationColumn = true;
        FavoritesNameColumnWidth = 320;
        FavoritesTypeColumnWidth = 140;
        FavoritesSizeColumnWidth = 85;
        FavoritesLocationColumnWidth = 200;
        ModelsShowTypeColumn = true;
        ModelsShowSizeColumn = true;
        ModelsShowArchiveColumn = true;
        ModelsNameColumnWidth = 240;
        ModelsTypeColumnWidth = 110;
        ModelsSizeColumnWidth = 82;
        ModelsArchiveColumnWidth = 155;
        AudioShowGroupColumn = true;
        AudioShowTracksColumn = true;
        AudioShowLengthColumn = true;
        AudioShowFormatColumn = true;
        AudioShowSizeColumn = true;
        AudioShowArchiveColumn = true;
        AudioNameColumnWidth = 260;
        AudioGroupColumnWidth = 145;
        AudioTracksColumnWidth = 56;
        AudioLengthColumnWidth = 64;
        AudioFormatColumnWidth = 135;
        AudioSizeColumnWidth = 82;
        AudioArchiveColumnWidth = 160;
        RadioBankShowTypeColumn = true;
        RadioBankShowTracksColumn = true;
        RadioBankShowLengthColumn = true;
        RadioBankShowSizeColumn = true;
        RadioBankShowArchiveColumn = true;
        RadioBankNameColumnWidth = 260;
        RadioBankTypeColumnWidth = 115;
        RadioBankTracksColumnWidth = 58;
        RadioBankLengthColumnWidth = 64;
        RadioBankSizeColumnWidth = 82;
        RadioBankArchiveColumnWidth = 155;
        RadioSongShowArtistColumn = true;
        RadioSongShowDurationColumn = true;
        RadioSongShowSizeColumn = true;
        RadioSongShowArchiveColumn = true;
        RadioSongNameColumnWidth = 260;
        RadioSongArtistColumnWidth = 170;
        RadioSongDurationColumnWidth = 70;
        RadioSongSizeColumnWidth = 82;
        RadioSongArchiveColumnWidth = 155;
    }

    private void SaveColumnLayout() => ColumnLayoutStore.Save(new ColumnLayout
    {
        AutoFit = AutoFitColumns,
        ShowNumber = ShowNumberColumn,
        ShowType = ShowTypeColumn,
        ShowSize = ShowSizeColumn,
        ShowLocation = ShowLocationColumn,
        NumberWidth = NumberColumnWidth,
        NameWidth = NameColumnWidth,
        TypeWidth = TypeColumnWidth,
        SizeWidth = SizeColumnWidth,
        LocationWidth = LocationColumnWidth,
        RadioAutoFit = RadioAutoFitColumns,
        RadioShowNumber = RadioShowNumberColumn,
        RadioShowTitle = RadioShowTitleColumn,
        RadioShowArtist = RadioShowArtistColumn,
        RadioShowKind = RadioShowKindColumn,
        RadioShowDuration = RadioShowDurationColumn,
        RadioShowSize = RadioShowSizeColumn,
        RadioShowArchive = RadioShowArchiveColumn,
        RadioNumberWidth = RadioNumberColumnWidth,
        RadioTitleWidth = RadioTitleColumnWidth,
        RadioArtistWidth = RadioArtistColumnWidth,
        RadioKindWidth = RadioKindColumnWidth,
        RadioDurationWidth = RadioDurationColumnWidth,
        RadioSizeWidth = RadioSizeColumnWidth,
        RadioArchiveWidth = RadioArchiveColumnWidth,
        FavoritesAutoFit = FavoritesAutoFitColumns,
        FavoritesShowName = FavoritesShowNameColumn,
        FavoritesShowType = FavoritesShowTypeColumn,
        FavoritesShowSize = FavoritesShowSizeColumn,
        FavoritesShowLocation = FavoritesShowLocationColumn,
        FavoritesNameWidth = FavoritesNameColumnWidth,
        FavoritesTypeWidth = FavoritesTypeColumnWidth,
        FavoritesSizeWidth = FavoritesSizeColumnWidth,
        FavoritesLocationWidth = FavoritesLocationColumnWidth,
        ModelsShowType = ModelsShowTypeColumn,
        ModelsShowSize = ModelsShowSizeColumn,
        ModelsShowArchive = ModelsShowArchiveColumn,
        ModelsNameWidth = ModelsNameColumnWidth,
        ModelsTypeWidth = ModelsTypeColumnWidth,
        ModelsSizeWidth = ModelsSizeColumnWidth,
        ModelsArchiveWidth = ModelsArchiveColumnWidth,
        TexturesShowFormat = TexturesShowFormatColumn,
        TexturesShowSize = TexturesShowSizeColumn,
        TexturesShowLocation = TexturesShowLocationColumn,
        TexturesNameWidth = TexturesNameColumnWidth,
        TexturesFormatWidth = TexturesFormatColumnWidth,
        TexturesSizeWidth = TexturesSizeColumnWidth,
        TexturesLocationWidth = TexturesLocationColumnWidth,
        TexturesPreviewWidth = TexturesPreviewPaneWidth,
        AudioShowGroup = AudioShowGroupColumn,
        AudioShowTracks = AudioShowTracksColumn,
        AudioShowLength = AudioShowLengthColumn,
        AudioShowFormat = AudioShowFormatColumn,
        AudioShowSize = AudioShowSizeColumn,
        AudioShowArchive = AudioShowArchiveColumn,
        AudioNameWidth = AudioNameColumnWidth,
        AudioGroupWidth = AudioGroupColumnWidth,
        AudioTracksWidth = AudioTracksColumnWidth,
        AudioLengthWidth = AudioLengthColumnWidth,
        AudioFormatWidth = AudioFormatColumnWidth,
        AudioSizeWidth = AudioSizeColumnWidth,
        AudioArchiveWidth = AudioArchiveColumnWidth,
        RadioBankShowType = RadioBankShowTypeColumn,
        RadioBankShowTracks = RadioBankShowTracksColumn,
        RadioBankShowLength = RadioBankShowLengthColumn,
        RadioBankShowSize = RadioBankShowSizeColumn,
        RadioBankShowArchive = RadioBankShowArchiveColumn,
        RadioBankNameWidth = RadioBankNameColumnWidth,
        RadioBankTypeWidth = RadioBankTypeColumnWidth,
        RadioBankTracksWidth = RadioBankTracksColumnWidth,
        RadioBankLengthWidth = RadioBankLengthColumnWidth,
        RadioBankSizeWidth = RadioBankSizeColumnWidth,
        RadioBankArchiveWidth = RadioBankArchiveColumnWidth,
        RadioSongShowArtist = RadioSongShowArtistColumn,
        RadioSongShowDuration = RadioSongShowDurationColumn,
        RadioSongShowSize = RadioSongShowSizeColumn,
        RadioSongShowArchive = RadioSongShowArchiveColumn,
        RadioSongNameWidth = RadioSongNameColumnWidth,
        RadioSongArtistWidth = RadioSongArtistColumnWidth,
        RadioSongDurationWidth = RadioSongDurationColumnWidth,
        RadioSongSizeWidth = RadioSongSizeColumnWidth,
        RadioSongArchiveWidth = RadioSongArchiveColumnWidth,
    });

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    private bool _canGoBack;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForwardCommand))]
    private bool _canGoForward;

    public string LocationText => CurrentNode?.Path ?? string.Empty;

    public string NameHeader => Header("Name");
    public string TypeHeader => Header("Type");
    public string SizeHeader => Header("Size");
    public string LocationHeader => Header("Location");

    private string Header(string column) =>
        SortColumn == column ? $"{column}  {(SortDescending ? "▾" : "▴")}" : column;

    partial void OnSortColumnChanged(string value) => NotifyHeaders();

    partial void OnSortDescendingChanged(bool value) => NotifyHeaders();

    private void NotifyHeaders()
    {
        OnPropertyChanged(nameof(NameHeader));
        OnPropertyChanged(nameof(TypeHeader));
        OnPropertyChanged(nameof(SizeHeader));
        OnPropertyChanged(nameof(LocationHeader));
    }

    public bool HasIndex => _all.Count > 0;

    partial void OnCurrentNodeChanged(TreeNode? value) => OnPropertyChanged(nameof(LocationText));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateTip), nameof(UpdateBadgeText), nameof(UpdateMenuText), nameof(UpdateStatusSummary))]
    private Update.UpdateInfo? _update;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(HasStagedUpdate), nameof(UpdateTip), nameof(UpdateBadgeText), nameof(UpdateMenuText), nameof(UpdateStatusSummary))]
    private Update.StagedUpdate? _stagedUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateStatusSummary))]
    private string _updateProgressText = string.Empty;

    public string UpdateStatusSummary =>
        !string.IsNullOrWhiteSpace(UpdateProgressText)
            ? UpdateProgressText
            : StagedUpdate is { } s
                ? $"Step 1 complete: {s.Info.Tag} downloaded to staging folder. Inspect files or click 'Install Update & Restart' when ready."
                : Update is { } u
                    ? $"Update available: {u.Tag} (installed: {RageForge.Gui.Update.Updater.CurrentVersionDisplay}). Click 'Download Build' to fetch it first."
                    : $"Up to date ({RageForge.Gui.Update.Updater.CurrentVersionDisplay}).";

    public bool HasUpdate => Update is not null || StagedUpdate is not null;

    public bool HasStagedUpdate => StagedUpdate is not null;

    public string UpdateBadgeText => StagedUpdate is not null
        ? "Apply & Restart"
        : Update is { } u ? $"Update {u.Tag}" : string.Empty;

    public string UpdateMenuText => StagedUpdate is not null
        ? "Apply Update & Restart"
        : "_Download / Prepare Update";

    public string UpdateTip => StagedUpdate is { } s
        ? $"CrabForge {s.Info.Tag} is downloaded and ready. Click to apply the update and restart."
        : Update is { } u
            ? $"CrabForge {u.Tag} is available (you have v{RageForge.Gui.Update.Updater.CurrentVersion}). Click to download and stage the update."
            : string.Empty;

    public async Task CheckForUpdateAsync()
    {
        try
        {
            Update = await RageForge.Gui.Update.Updater.CheckAsync();
        }
        catch (Exception)
        {
            Update = null;
        }
    }

    private const int UpdateCheckCooldownTotalSeconds = 15;
    private CancellationTokenSource? _updateCooldownCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckForUpdateMenuText))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdateManualCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckForUpdateMenuText))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdateManualCommand))]
    private int _updateCheckCooldownSeconds;

    public string CheckForUpdateMenuText => IsCheckingForUpdates
        ? "Checking for Updates..."
        : UpdateCheckCooldownSeconds > 0
            ? $"Check for _Updates ({UpdateCheckCooldownSeconds}s)"
            : "Check for _Updates";

    private bool CanCheckForUpdateManual() => !IsCheckingForUpdates && UpdateCheckCooldownSeconds <= 0;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdateManual))]
    private async Task CheckForUpdateManualAsync()
    {
        if (!CanCheckForUpdateManual()) return;

        IsCheckingForUpdates = true;
        StartUpdateCheckCooldown();
        Status = "Checking for updates...";
        try
        {
            Update = await RageForge.Gui.Update.Updater.CheckAsync();
            Status = StagedUpdate is { } s
                ? $"Update {s.Info.Tag} is ready. Click 'Apply & Restart' when ready."
                : Update is { } u
                    ? $"Update available: {u.Tag} (click 'Update {u.Tag}' in toolbar to download)"
                    : $"Up to date (v{RageForge.Gui.Update.Updater.CurrentVersion}).";
        }
        catch (Exception ex)
        {
            Status = $"Update check failed: {ex.Message}";
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private void StartUpdateCheckCooldown()
    {
        _updateCooldownCts?.Cancel();
        _updateCooldownCts?.Dispose();
        var cts = new CancellationTokenSource();
        _updateCooldownCts = cts;
        UpdateCheckCooldownSeconds = UpdateCheckCooldownTotalSeconds;
        _ = RunUpdateCheckCooldownAsync(cts.Token);
    }

    private async Task RunUpdateCheckCooldownAsync(CancellationToken ct)
    {
        try
        {
            while (UpdateCheckCooldownSeconds > 0 && !ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct);
                UpdateCheckCooldownSeconds = Math.Max(0, UpdateCheckCooldownSeconds - 1);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (StagedUpdate is not null)
        {
            ApplyStagedUpdate();
            return;
        }
        await DownloadUpdateAsync();
    }

    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var u = Update ?? await RageForge.Gui.Update.Updater.CheckAsync();
            if (u is null)
            {
                if (RageForge.Gui.Update.Updater.FindGitRepoRoot() is { } gitRoot)
                {
                    u = new Update.UpdateInfo(RageForge.Gui.Update.Updater.CurrentVersion, "git-main", "", null, gitRoot);
                }
                else
                {
                    UpdateProgressText = string.Empty;
                    Status = $"Already up to date ({RageForge.Gui.Update.Updater.CurrentVersionDisplay}).";
                    return;
                }
            }

            Update = u;
            var staged = await RageForge.Gui.Update.Updater.PrepareAsync(u, new Progress<string>(s =>
            {
                UpdateProgressText = s;
                Status = s;
            }));
            UpdateProgressText = string.Empty;
            if (staged is not null)
            {
                StagedUpdate = staged;
                Status = $"Downloaded {u.Tag}. Inspect the folder or click 'Install Update & Restart' to apply.";
            }
        }
        catch (Exception ex)
        {
            UpdateProgressText = string.Empty;
            Status = $"Update download failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenStagedUpdateFolder()
    {
        if (StagedUpdate is { } ready)
            RageForge.Gui.Update.Updater.OpenFolder(ready.StagingFolder);
    }

    [RelayCommand]
    private void ApplyStagedUpdate()
    {
        if (StagedUpdate is not { } ready) return;
        RageForge.Gui.Update.Updater.LaunchStaged(ready);
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    [RelayCommand]
    private void OpenUpdatePage()
    {
        if (Update is not { } u) return;
        try
        {
            RageForge.Gui.Update.Updater.OpenReleasePage(u);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status = $"Cannot open the release page: {ex.Message}";
        }
    }

    public string ThemeGlyph => IsDark ? "" : "";

    public string ThemeTip => IsDark ? "Switch to light theme" : "Switch to dark theme";

    [RelayCommand]
    private void ToggleTheme() => IsDark = !IsDark;

    partial void OnIsDarkChanged(bool value)
    {
        ApplyTheme(value);
        OnPropertyChanged(nameof(ThemeGlyph));
        OnPropertyChanged(nameof(ThemeTip));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ThemePath)!);
            File.WriteAllText(ThemePath, value ? "dark" : "light");
        }
        catch (IOException)
        {
        }
    }

    private static void ApplyTheme(bool dark)
    {
        if (Avalonia.Application.Current is { } app)
            app.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
    }

    public Task<TextureCatalog> GetCatalogAsync()
    {
        var root = FolderPath;
        if (_catalogTask is null || _catalogRoot != root)
        {
            _catalogRoot = root;
            _catalogTask = Task.Run(() =>
            {
                try
                {
                    return Directory.Exists(root) ? TextureCatalog.Build(root) : new TextureCatalog();
                }
                catch (Exception)
                {
                    return new TextureCatalog();
                }
            });
        }
        return _catalogTask;
    }

    public async Task OpenGameFolderAsync(string folder)
    {
        FolderPath = folder;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            await File.WriteAllTextAsync(SettingsPath, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write("save settings", ex);
        }
        await InitializeAsync();
    }

    public async Task InitializeAsync(bool allowPrompts = true)
    {
        try
        {
            await InitializeCoreAsync(allowPrompts);
        }
        catch (Exception ex)
        {
            CrashLog.Write("open game folder", ex);
            Status = $"Cannot open the game folder: {ex.Message} (details in {CrashLog.PathName})";
        }
    }

    public void RaiseStartupPromptsIfNeeded()
    {
        if (!Directory.Exists(FolderPath))
        {
            FirstLaunchPromptRequested?.Invoke();
            return;
        }
        if (_archiveNodes.Count > 0 && !HasIndex)
            IndexScanPromptRequested?.Invoke(_archiveNodes.Count);
    }

    private async Task InitializeCoreAsync(bool allowPrompts)
    {
        _back.Clear();
        _forward.Clear();
        UpdateHistory();
        _all = [];
        _byCategory = [];
        _byArchive = [];
        _stores = [];
        _catalogTask = null;
        foreach (var r in Roots)
        {
            r.ReplaceChildren([]);
            r.Count = -1;
        }

        if (!Directory.Exists(FolderPath))
        {
            Status = "Use File > Open game folder to start.";
            Navigate(_archivesRoot);
            if (allowPrompts)
                FirstLaunchPromptRequested?.Invoke();
            return;
        }

        var root = FolderPath;
        _archiveNodes.Clear();
        _folderDirs = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase) { [string.Empty] = _archivesRoot };

        var (showNotes, notes) = NoteSnapshot();
        var catalogTask = GetCatalogAsync();
        IsBusy = true;
        Status = "Loading game folder...";

        TreeBuildResult skeleton;
        List<IndexEntry>? cachedIndex = null;
        IndexBuildResult? indexBuild = null;
        TextureCatalog? catalog = null;
        string? indexError = null;
        try
        {
            var skeletonTask = Task.Run(() => BuildArchiveTree(root, _archivesRoot, showNotes, notes));
            var indexTask = Task.Run(() =>
            {
                try { return (Entries: GameIndexer.LoadCached(root, GameIndexer.DefaultIndexDir), Error: (string?)null); }
                catch (Exception ex) { return (Entries: (List<IndexEntry>?)null, Error: ex.Message); }
            });

            await Task.WhenAll(skeletonTask, indexTask, catalogTask);
            skeleton = skeletonTask.Result;
            (cachedIndex, indexError) = indexTask.Result;
            catalog = catalogTask.Result;

            if (root != FolderPath) return;

            var storeList = catalog.Stores;
            indexBuild = await Task.Run(() =>
            {
                if (storeList.Count > 0)
                    MergeStoresIntoDetachedTree(root, storeList, skeleton, _archivesRoot, showNotes, notes);

                if (cachedIndex is null)
                    return (IndexBuildResult?)null;

                var built = BuildIndexNodes(cachedIndex, skeleton.ArchiveNodes, _categoriesRoot, showNotes, notes);
                foreach (var arc in skeleton.ArchiveNodes)
                {
                    if (arc.Archive is not null && built.ArchiveChildren.TryGetValue(arc.Archive, out var info))
                    {
                        arc.ReplaceChildren(info.Children);
                        arc.Count = info.Count;
                    }
                }
                return built;
            });
        }
        finally
        {
            IsBusy = false;
        }
        if (root != FolderPath) return;

        _stores = catalog is not null ? [.. catalog.Stores] : [];
        Textures.Invalidate();
        Videos.Invalidate();
        if (IsTexturesMode)
            Textures.Activate();
        if (IsVideoMode)
            Videos.Activate();
        _folderDirs = skeleton.FolderDirs;
        _archiveNodes.AddRange(skeleton.ArchiveNodes);
        _archivesRoot.Count = _archiveNodes.Count;
        _archivesRoot.ReplaceChildren(skeleton.RootChildren);
        _archivesRoot.IsExpanded = true;

        if (cachedIndex is not null && indexBuild is { } builtIndex)
        {
            _all = cachedIndex;
            _byCategory = builtIndex.ByCategory;
            _byArchive = builtIndex.ByArchive;
            OnPropertyChanged(nameof(HasIndex));
            World.Refresh();

            _categoriesRoot.ReplaceChildren(builtIndex.CategoryChildren);
            _categoriesRoot.Count = cachedIndex.Count > 0 ? cachedIndex.Count : -1;
            _categoriesRoot.IsExpanded = cachedIndex.Count > 0;

            Navigate(cachedIndex.Count > 0 ? _categoriesRoot : _archivesRoot, record: false);
            Favorites.Refresh();

            Status = cachedIndex.Count == 0
                ? "No index for this folder yet. Use Index > Build index (one-time scan, cached per archive)."
                : $"Index loaded: {cachedIndex.Count:N0} entries found by scanning (tables of contents are encrypted and not decrypted; names come from resource data or are generated).";
        }
        else
        {
            Navigate(_archivesRoot, record: false);
            Favorites.Refresh();
            if (indexError is not null)
                Status = $"Cannot load the index: {indexError}";
        }

        if (allowPrompts && _archiveNodes.Count > 0 && !HasIndex)
            IndexScanPromptRequested?.Invoke(_archiveNodes.Count);
    }

    private static void MergeStoresIntoDetachedTree(
        string root,
        IReadOnlyList<TtpfStore> stores,
        TreeBuildResult skeleton,
        TreeNode archivesRoot,
        bool showNotes,
        Dictionary<string, string>? notes)
    {
        var merge = BuildStoreMerge(root, stores, skeleton.FolderDirs, archivesRoot, showNotes, notes);
        if (merge.AffectedParents.Count == 0)
            return;

        foreach (var (rel, node) in merge.NewDirectories)
            skeleton.FolderDirs[rel] = node;

        foreach (var rel in merge.AffectedParents)
        {
            if (merge.NewDirectories.ContainsKey(rel))
                continue;

            if (rel.Length == 0)
            {
                if (merge.NewDirectoriesByParent.TryGetValue(rel, out var newDirs))
                {
                    newDirs.Sort(TreeNodeNameComparison);
                    foreach (var dir in newDirs)
                        InsertSortedDetachedChild(skeleton.RootChildren, dir);
                }
                if (merge.StoresByParent.TryGetValue(rel, out var newStores))
                {
                    newStores.Sort(TreeNodeNameComparison);
                    foreach (var storeNode in newStores)
                        InsertSortedDetachedChild(skeleton.RootChildren, storeNode);
                }
                continue;
            }

            if (!skeleton.FolderDirs.TryGetValue(rel, out var parent))
                continue;

            if (merge.NewDirectoriesByParent.TryGetValue(rel, out var dirs))
            {
                dirs.Sort(TreeNodeNameComparison);
                foreach (var dir in dirs)
                    InsertSortedTreeChild(parent.Children, dir);
            }
            if (merge.StoresByParent.TryGetValue(rel, out var storeNodes))
            {
                storeNodes.Sort(TreeNodeNameComparison);
                foreach (var storeNode in storeNodes)
                    InsertSortedTreeChild(parent.Children, storeNode);
            }
        }
    }

    private static void InsertSortedDetachedChild(List<TreeNode> children, TreeNode item)
    {
        int itemGroup = TreeChildGroupOrder(item.Kind);
        int idx = 0;
        while (idx < children.Count)
        {
            int curGroup = TreeChildGroupOrder(children[idx].Kind);
            if (curGroup > itemGroup)
                break;
            if (curGroup == itemGroup && TreeNodeNameComparison(children[idx], item) > 0)
                break;
            idx++;
        }
        children.Insert(idx, item);
    }

    private readonly record struct TreeBuildResult(
        List<TreeNode> RootChildren,
        Dictionary<string, TreeNode> FolderDirs,
        List<TreeNode> ArchiveNodes);

    private static TreeBuildResult BuildArchiveTree(string root, TreeNode archivesRoot, bool showNotes, Dictionary<string, string>? notes)
    {
        var folderDirs = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase) { [string.Empty] = archivesRoot };
        var archiveNodes = new List<TreeNode>();
        var childDirs = new Dictionary<string, List<TreeNode>>(StringComparer.OrdinalIgnoreCase);
        var childArchives = new Dictionary<string, List<TreeNode>>(StringComparer.OrdinalIgnoreCase);

        var files = RageForge.Core.Index.GameIndexer.FindFiles(root, "*.rpf")
            .Select(f => (Full: f, Rel: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var dirSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, rel) in files)
        {
            var dir = ParentOf(rel);
            while (dir.Length > 0 && dirSet.Add(dir))
                dir = ParentOf(dir);
        }

        foreach (var rel in dirSet.OrderBy(DepthOf).ThenBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var parentRel = ParentOf(rel);
            var node = new TreeNode { Kind = NodeKind.Directory, Name = NameOf(rel), Parent = folderDirs[parentRel] };
            if (showNotes) node.Note = notes?.GetValueOrDefault(node.Path);
            folderDirs[rel] = node;
            GetList(childDirs, parentRel).Add(node);
        }

        foreach (var (full, rel) in files)
        {
            ulong size = 0;
            try { size = (ulong)new FileInfo(full).Length; } catch { }
            var parentRel = ParentOf(rel);
            var node = new TreeNode
            {
                Kind = NodeKind.Archive,
                Name = NameOf(rel),
                Archive = rel,
                Parent = folderDirs[parentRel],
                FileSize = size,
            };
            if (showNotes) node.Note = notes?.GetValueOrDefault(node.Path);
            GetList(childArchives, parentRel).Add(node);
            archiveNodes.Add(node);
        }

        var rootChildren = new List<TreeNode>();
        AppendSorted(rootChildren, childDirs, string.Empty);
        AppendSorted(rootChildren, childArchives, string.Empty);

        foreach (var (rel, node) in folderDirs)
        {
            if (rel.Length == 0) continue;
            var combined = new List<TreeNode>();
            AppendSorted(combined, childDirs, rel);
            AppendSorted(combined, childArchives, rel);
            node.ReplaceChildren(combined);
        }

        return new TreeBuildResult(rootChildren, folderDirs, archiveNodes);
    }

    private static string ParentOf(string rel)
    {
        int slash = rel.LastIndexOf('/');
        return slash < 0 ? string.Empty : rel[..slash];
    }

    private static string NameOf(string rel)
    {
        int slash = rel.LastIndexOf('/');
        return slash < 0 ? rel : rel[(slash + 1)..];
    }

    private static int DepthOf(string rel) => rel.Count(c => c == '/');

    private static List<TreeNode> GetList(Dictionary<string, List<TreeNode>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        return list;
    }

    private static void AppendSorted(List<TreeNode> target, Dictionary<string, List<TreeNode>> map, string key)
    {
        if (!map.TryGetValue(key, out var list)) return;
        list.Sort(TreeNodeNameComparison);
        target.AddRange(list);
    }

    private static readonly Comparison<TreeNode> TreeNodeNameComparison =
        (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private (bool ShowNotes, Dictionary<string, string>? Notes) NoteSnapshot()
    {
        bool showNotes = TagVisibility.ShowCustomNames
            && TagVisibility.IsCategoryEnabled(TagVisibilitySettings.FoldersCategoryKey);
        return (showNotes, showNotes ? FavoritesStore.GetAllNotesSnapshot() : null);
    }

    private readonly record struct StoreMergeResult(
        Dictionary<string, TreeNode> NewDirectories,
        Dictionary<string, List<TreeNode>> NewDirectoriesByParent,
        Dictionary<string, List<TreeNode>> StoresByParent,
        List<string> AffectedParents);

    private async Task LoadTextureStoresAsync(Task<TextureCatalog>? catalogTask = null)
    {
        var task = catalogTask ?? GetCatalogAsync();
        TextureCatalog catalog;
        try
        {
            catalog = await task;
        }
        catch (Exception ex)
        {
            CrashLog.Write("texture stores", ex);
            Status = $"Cannot read the texture stores: {ex.Message} (details in {CrashLog.PathName})";
            return;
        }
        if (task != _catalogTask) return;

        var root = FolderPath;
        var existingDirs = _folderDirs;
        var (showNotes, notes) = NoteSnapshot();

        StoreMergeResult merge;
        try
        {
            merge = await Task.Run(() => BuildStoreMerge(root, catalog.Stores, existingDirs, _archivesRoot, showNotes, notes));
        }
        catch (Exception ex)
        {
            CrashLog.Write("texture store tree", ex);
            Status = $"Cannot build the texture store tree: {ex.Message} (details in {CrashLog.PathName})";
            return;
        }
        if (root != FolderPath || task != _catalogTask) return;

        _stores = [.. catalog.Stores];
        Textures.Invalidate();
        Videos.Invalidate();
        if (IsTexturesMode)
            Textures.Activate();
        if (IsVideoMode)
            Videos.Activate();
        if (merge.AffectedParents.Count == 0)
            return;

        foreach (var (rel, node) in merge.NewDirectories)
            _folderDirs[rel] = node;

        var affectedNodes = new HashSet<TreeNode>();
        foreach (var rel in merge.AffectedParents)
        {
            if (merge.NewDirectories.ContainsKey(rel))
                continue;
            TreeNode? parent = rel.Length == 0
                ? _archivesRoot
                : _folderDirs.GetValueOrDefault(rel);
            if (parent is null) continue;
            affectedNodes.Add(parent);

            if (merge.NewDirectoriesByParent.TryGetValue(rel, out var newDirs))
            {
                newDirs.Sort(TreeNodeNameComparison);
                foreach (var dir in newDirs)
                    InsertSortedTreeChild(parent.Children, dir);
            }
            if (merge.StoresByParent.TryGetValue(rel, out var newStores))
            {
                newStores.Sort(TreeNodeNameComparison);
                foreach (var storeNode in newStores)
                    InsertSortedTreeChild(parent.Children, storeNode);
            }
        }

        if (!string.IsNullOrWhiteSpace(TreeFilter))
            OnTreeFilterChanged(TreeFilter);
        Favorites.Refresh();
        if (CurrentNode is not null && affectedNodes.Contains(CurrentNode))
            Refresh();
    }

    private static int TreeChildGroupOrder(NodeKind kind) => kind switch
    {
        NodeKind.Directory => 0,
        NodeKind.Archive => 1,
        NodeKind.TextureStore => 2,
        _ => 3,
    };

    private static void InsertSortedTreeChild(ObservableCollection<TreeNode> children, TreeNode item)
    {
        int itemGroup = TreeChildGroupOrder(item.Kind);
        int idx = 0;
        while (idx < children.Count)
        {
            int curGroup = TreeChildGroupOrder(children[idx].Kind);
            if (curGroup > itemGroup)
                break;
            if (curGroup == itemGroup && TreeNodeNameComparison(children[idx], item) > 0)
                break;
            idx++;
        }
        children.Insert(idx, item);
    }

    private static StoreMergeResult BuildStoreMerge(
        string root,
        IReadOnlyList<TtpfStore> stores,
        Dictionary<string, TreeNode> existingDirs,
        TreeNode archivesRoot,
        bool showNotes,
        Dictionary<string, string>? notes)
    {
        var newDirs = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
        var newDirsByParent = new Dictionary<string, List<TreeNode>>(StringComparer.OrdinalIgnoreCase);
        var storesByParent = new Dictionary<string, List<TreeNode>>(StringComparer.OrdinalIgnoreCase);
        var neededDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var ordered = stores.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var store in ordered)
        {
            var rel = Path.GetRelativePath(root, store.Path).Replace('\\', '/');
            var parentRel = ParentOf(rel);
            var dir = parentRel;
            while (dir.Length > 0 && !existingDirs.ContainsKey(dir) && neededDirs.Add(dir))
                dir = ParentOf(dir);
        }

        foreach (var rel in neededDirs.OrderBy(DepthOf).ThenBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var parentRel = ParentOf(rel);
            var parent = parentRel.Length == 0
                ? archivesRoot
                : existingDirs.TryGetValue(parentRel, out var existing) ? existing : newDirs[parentRel];
            var node = new TreeNode { Kind = NodeKind.Directory, Name = NameOf(rel), Parent = parent };
            if (showNotes) node.Note = notes?.GetValueOrDefault(node.Path);
            newDirs[rel] = node;
            GetList(newDirsByParent, parentRel).Add(node);
        }

        foreach (var store in ordered)
        {
            var rel = Path.GetRelativePath(root, store.Path).Replace('\\', '/');
            var parentRel = ParentOf(rel);
            var parent = parentRel.Length == 0
                ? archivesRoot
                : existingDirs.TryGetValue(parentRel, out var existing) ? existing : newDirs[parentRel];
            ulong size = 0;
            try { size = (ulong)new FileInfo(store.Path).Length; } catch { }
            var node = new TreeNode
            {
                Kind = NodeKind.TextureStore,
                Name = NameOf(rel),
                Store = store,
                Parent = parent,
                Count = store.Textures.Count,
                FileSize = size,
            };
            if (showNotes) node.Note = notes?.GetValueOrDefault(node.Path);
            GetList(storesByParent, parentRel).Add(node);
        }

        foreach (var (rel, node) in newDirs)
        {
            var combined = new List<TreeNode>();
            AppendSorted(combined, newDirsByParent, rel);
            AppendSorted(combined, storesByParent, rel);
            node.ReplaceChildren(combined);
        }

        var affected = new HashSet<string>(newDirsByParent.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var key in storesByParent.Keys)
            affected.Add(key);

        return new StoreMergeResult(newDirs, newDirsByParent, storesByParent, [.. affected]);
    }

    [RelayCommand]
    private async Task LoadIndexAsync()
    {
        var root = FolderPath;
        if (!Directory.Exists(root)) return;
        IsBusy = true;
        Status = "Loading index...";
        try
        {
            var all = await Task.Run(() => GameIndexer.LoadCached(root, GameIndexer.DefaultIndexDir));
            if (root != FolderPath) return;
            await SetIndexAsync(all);
            Status = all.Count == 0
                ? "No index for this folder yet. Use Index > Build index (one-time scan, cached per archive)."
                : $"Index loaded: {all.Count:N0} entries found by scanning (tables of contents are encrypted and not decrypted; names come from resource data or are generated).";
        }
        catch (Exception ex)
        {
            Status = $"Cannot load the index: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task BuildIndexAsync()
    {
        var root = FolderPath;
        if (!Directory.Exists(root))
        {
            Status = "Open the game folder first.";
            return;
        }
        IsBusy = true;
        using var cts = _indexCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var all = await Task.Run(() => GameIndexer.IndexGame(root, GameIndexer.DefaultIndexDir, progress, cts.Token), cts.Token);
            if (root != FolderPath) return;
            await SetIndexAsync(all);
            Status = $"Index ready: {all.Count:N0} entries found by scanning (tables of contents are encrypted and not decrypted; names come from resource data or are generated).";
        }
        catch (OperationCanceledException)
        {
            Status = "Indexing cancelled. Finished archives stay cached.";
        }
        catch (Exception ex)
        {
            Status = $"Indexing failed: {ex.Message}";
        }
        finally
        {
            _indexCts = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelIndex() => _indexCts?.Cancel();

    private readonly record struct IndexBuildResult(
        Dictionary<AssetCategory, List<IndexEntry>> ByCategory,
        Dictionary<(string, AssetCategory), List<IndexEntry>> ByArchive,
        List<TreeNode> CategoryChildren,
        Dictionary<string, (List<TreeNode> Children, int Count)> ArchiveChildren);

    private async Task SetIndexAsync(List<IndexEntry> all)
    {
        var archiveSnapshot = _archiveNodes.ToList();
        var (showNotes, notes) = NoteSnapshot();

        var build = await Task.Run(() => BuildIndexNodes(all, archiveSnapshot, _categoriesRoot, showNotes, notes));

        _all = all;
        _byCategory = build.ByCategory;
        _byArchive = build.ByArchive;
        OnPropertyChanged(nameof(HasIndex));
        World.Refresh();

        _categoriesRoot.ReplaceChildren(build.CategoryChildren);
        _categoriesRoot.Count = all.Count > 0 ? all.Count : -1;
        _categoriesRoot.IsExpanded = all.Count > 0;

        foreach (var arc in _archiveNodes)
        {
            if (arc.Archive is not null && build.ArchiveChildren.TryGetValue(arc.Archive, out var info))
            {
                arc.ReplaceChildren(info.Children);
                arc.Count = info.Count;
            }
            else
            {
                arc.ReplaceChildren([]);
                arc.Count = -1;
            }
        }

        if (all.Count > 0 && CurrentNode == _archivesRoot)
            Navigate(_categoriesRoot, record: false);
        else
            Refresh();
        Favorites.Refresh();
    }

    private static IndexBuildResult BuildIndexNodes(
        List<IndexEntry> all,
        List<TreeNode> archiveSnapshot,
        TreeNode categoriesRoot,
        bool showNotes,
        Dictionary<string, string>? notes)
    {
        var byCategory = all.GroupBy(e => e.Category).ToDictionary(g => g.Key, g => g.ToList());
        var byArchive = all.GroupBy(e => (e.Archive, e.Category)).ToDictionary(g => g.Key, g => g.ToList());

        var categoryChildren = new List<TreeNode>(byCategory.Count);
        foreach (var (category, list) in byCategory.OrderBy(k => k.Key))
        {
            var node = new TreeNode
            {
                Kind = NodeKind.Category,
                Name = Categorizer.Label(category),
                Category = category,
                Parent = categoriesRoot,
                Count = list.Count,
            };
            if (showNotes) node.Note = notes?.GetValueOrDefault(node.Path);
            categoryChildren.Add(node);
        }

        var perArchive = byArchive
            .GroupBy(kv => kv.Key.Item1, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(kv => kv.Key.Item2).ToList(),
                StringComparer.OrdinalIgnoreCase);

        var archiveChildren = new Dictionary<string, (List<TreeNode>, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var arc in archiveSnapshot)
        {
            if (arc.Archive is null || !perArchive.TryGetValue(arc.Archive, out var groups))
                continue;
            var children = new List<TreeNode>(groups.Count);
            int count = 0;
            foreach (var group in groups)
            {
                var node = new TreeNode
                {
                    Kind = NodeKind.ArchiveCategory,
                    Name = Categorizer.Label(group.Key.Item2),
                    Category = group.Key.Item2,
                    Archive = arc.Archive,
                    Parent = arc,
                    Count = group.Value.Count,
                };
                if (showNotes) node.Note = notes?.GetValueOrDefault(node.Path);
                children.Add(node);
                count += group.Value.Count;
            }
            archiveChildren[arc.Archive] = (children, count);
        }

        return new IndexBuildResult(byCategory, byArchive, categoryChildren, archiveChildren);
    }

    public const string EncryptedTocNotice =
        "The archive's table of contents is encrypted and CrabForge does not decrypt it. Entries were located by scanning for compressed data: archive paths and file names from the table of contents are not available. Displayed names come from data inside each resource, or are generated.";

    partial void OnSelectedTreeNodeChanged(TreeNode? value)
    {
        if (!_navigating && value is not null && value != CurrentNode)
            Navigate(value);
        if (value is { Kind: NodeKind.Archive })
            Status = $"{value.Name}: {EncryptedTocNotice}";
    }

    public void Navigate(TreeNode node, bool record = true)
    {
        Navigate(node, record, autoRefresh: true);
    }

    public void Navigate(TreeNode node, bool record, bool autoRefresh)
    {
        if (CurrentNode is { } prev && prev != node)
        {
            if (AudioPreview.IsOpen) AudioPreview.Close();
            if (ModelPreview.IsOpen) ModelPreview.Close();
        }
        if (record && CurrentNode is { } cur && cur != node)
        {
            _back.Push(cur);
            _forward.Clear();
        }
        _navigating = true;
        try
        {
            CurrentNode = node;
            for (var p = node.Parent; p is not null; p = p.Parent)
                p.IsExpanded = true;
            SelectedTreeNode = node.Kind == NodeKind.Search ? null : node;
        }
        finally
        {
            _navigating = false;
        }
        UpdateHistory();
        _selectedExtensionFilter = AllExtensionsKey;
        _silentSearch = true;
        if (node.Kind != NodeKind.Search)
            SearchText = string.Empty;
        _silentSearch = false;
        if (!_hasExplicitViewMode)
        {
            if (node.Kind == NodeKind.TextureStore || node.Category == AssetCategory.TextureDicts)
                IsGalleryView = true;
            else if (node.Category is AssetCategory.Audio or AssetCategory.Video or AssetCategory.Configs or AssetCategory.UiText or AssetCategory.Shaders)
                IsGalleryView = false;
        }
        if (autoRefresh)
            Refresh();
    }

    public async Task<RowItem?> RevealInArchiveAsync(RowItem? row)
    {
        if (row is null || (row.Entry is null && row.Store is null))
            return null;

        TreeNode? FindNode(TreeNode root, Func<TreeNode, bool> predicate)
        {
            if (predicate(root)) return root;
            foreach (var c in root.Children)
                if (FindNode(c, predicate) is { } match)
                    return match;
            return null;
        }

        TreeNode? target = null;
        if (row.Entry is { } entry)
        {
            var arcNode = FindNode(_archivesRoot, n => n.Kind == NodeKind.Archive && string.Equals(n.Archive, entry.Archive, StringComparison.OrdinalIgnoreCase));
            if (arcNode is not null)
            {
                target = arcNode.Children.FirstOrDefault(c => c.Kind == NodeKind.ArchiveCategory && c.Category == entry.Category)
                    ?? arcNode;
            }
        }
        else if (row.Store is { } store)
        {
            target = FindNode(_archivesRoot, n => n.Kind == NodeKind.TextureStore && string.Equals(n.Store?.Path, store.Path, StringComparison.OrdinalIgnoreCase));
        }

        if (target is null)
        {
            Status = "Could not locate this item in the archive tree.";
            return null;
        }

        IsExplorerMode = true;
        Navigate(target, record: true, autoRefresh: false);
        await RefreshRowsAsync(debounce: false);

        var targetKey = row.FavoriteKey ?? FavoritesStore.KeyOf(row, FolderPath);
        var match = Rows.FirstOrDefault(r => string.Equals(r.FavoriteKey, targetKey, StringComparison.Ordinal))
            ?? (row.Entry is { } e ? Rows.FirstOrDefault(r => r.Entry == e) : null);
        if (match is not null)
        {
            SelectedRow = match;
            Status = $"Revealed in {target.Archive ?? target.Name} (showing all {Rows.Count:N0} items).";
        }
        return match;
    }

    private void UpdateHistory()
    {
        CanGoBack = _back.Count > 0;
        CanGoForward = _forward.Count > 0;
    }

    [RelayCommand]
    private void Back()
    {
        if (_back.Count == 0 || CurrentNode is null) return;
        _forward.Push(CurrentNode);
        Navigate(_back.Pop(), record: false);
    }

    [RelayCommand]
    private void Forward()
    {
        if (_forward.Count == 0 || CurrentNode is null) return;
        _back.Push(CurrentNode);
        Navigate(_forward.Pop(), record: false);
    }

    [RelayCommand]
    private void Up()
    {
        if (CurrentNode?.Parent is { } p)
            Navigate(p);
    }

    [RelayCommand]
    private void GlobalSearch()
    {
        var q = SearchText.Trim();
        if (q.Length == 0) return;
        if (!HasIndex)
        {
            Status = "Global search needs the index (Index > Load or Build).";
            return;
        }
        Navigate(new TreeNode { Kind = NodeKind.Search, Name = $"Search \"{q}\"", Query = q });
    }

    [RelayCommand]
    private void SortBy(string column)
    {
        if (SortColumn == column)
            SortDescending = !SortDescending;
        else
        {
            SortColumn = column;
            SortDescending = false;
        }
        Refresh();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!_silentSearch && CurrentNode?.Kind != NodeKind.Search)
            _ = RefreshRowsAsync(debounce: true);
    }

    [RelayCommand]
    private void Refresh() => _ = RefreshRowsAsync(debounce: false);

    private async Task RefreshRowsAsync(bool debounce)
    {
        _rowsCts?.Cancel();
        _rowsCts?.Dispose();
        var cts = _rowsCts = new CancellationTokenSource();
        var node = CurrentNode;
        if (node is null) return;
        var filter = node.Kind == NodeKind.Search ? string.Empty : SearchText.Trim();
        var column = SortColumn;
        bool desc = SortDescending;
        var folders = node.Children.ToList();

        List<RowItem> rows;
        int total;
        try
        {
            if (debounce)
                await Task.Delay(180, cts.Token);
            (rows, total) = await Task.Run(() => BuildRows(node, folders, filter, column, desc, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested || node != CurrentNode) return;

        _unfilteredRows = rows;
        _unfilteredTotal = total;
        UpdateExtensionFilters();
        ApplyExtensionFilter();
        if (node.Kind == NodeKind.Archive && node.Children.Count == 0)
            Status = "Build the index (Index > Build index) to browse this archive.";
    }

    private List<IndexEntry> EntriesOf(TreeNode node) => node.Kind switch
    {
        NodeKind.Category when node.Category is { } c => _byCategory.GetValueOrDefault(c) ?? [],
        NodeKind.ArchiveCategory when node.Category is { } c && node.Archive is { } a => _byArchive.GetValueOrDefault((a, c)) ?? [],
        _ => [],
    };

    private (List<RowItem>, int) BuildRows(TreeNode node, List<TreeNode> folders, string filter, string column, bool desc, CancellationToken ct)
    {
        bool Match(string name) => filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var folderRows = folders.Where(f => Match(f.Name)).Select(f => AnnotateFavorite(RowItem.ForFolder(f))).ToList();
        Comparison<RowItem> rowCmp = column switch
        {
            "Type" => (a, b) => string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase),
            "Size" => (a, b) => a.Size.CompareTo(b.Size),
            "Location" => (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        };
        Comparison<RowItem> rowOrder = desc ? (a, b) => rowCmp(b, a) : rowCmp;
        folderRows.Sort(rowOrder);
        int maxRows = node.Category == AssetCategory.Audio ? MaxAudioRows : MaxRows;
        int room = Math.Max(0, maxRows - folderRows.Count);

        if (node.Kind == NodeKind.FavoritesRoot)
        {
            var favRows = Favorites.BuildRows(filter, "All", column, desc);
            return (favRows.Take(MaxRows).ToList(), favRows.Count);
        }

        if (node.Kind == NodeKind.TextureStore && node.Store is { } store)
        {
            var textures = store.Textures
                .Where(t => Match(t.HashHex) || Match(t.FormatName) || Match(HashNamesStore.TryGet(t.HashHex) ?? string.Empty))
                .Select(t => AnnotateFavorite(RowItem.ForTexture(store, t, FolderPath)))
                .ToList();
            ct.ThrowIfCancellationRequested();
            textures.Sort(rowOrder);
            int totalTex = folderRows.Count + textures.Count;
            folderRows.AddRange(textures.Take(room));
            return (folderRows, totalTex);
        }

        var source = node.Kind == NodeKind.Search ? _all : EntriesOf(node);
        var needle = node.Kind == NodeKind.Search ? node.Query ?? string.Empty : filter;
        var matched = new List<IndexEntry>();
        for (int i = 0; i < source.Count; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            var e = source[i];
            if (needle.Length == 0 || e.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || (FavoritesStore.TryGet(FavoritesStore.KeyOf(e))?.Label.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)
                || (FavoritesStore.GetLabel(FavoritesStore.KeyOf(e))?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false))
                matched.Add(e);
        }
        int total = folderRows.Count + matched.Count;

        IEnumerable<IndexEntry> ordered;
        if (column == "Type")
        {
            var keys = new string[matched.Count];
            for (int i = 0; i < keys.Length; i++) keys[i] = RowItem.TypeOf(matched[i]);
            var arr = matched.ToArray();
            Array.Sort(keys, arr, StringComparer.OrdinalIgnoreCase);
            ordered = desc ? arr.Reverse() : arr;
        }
        else
        {
            Comparison<IndexEntry> cmp = column switch
            {
                "Size" => (a, b) => a.Size.CompareTo(b.Size),
                "Location" => (a, b) => string.Compare(a.Archive, b.Archive, StringComparison.OrdinalIgnoreCase) is var c and not 0 ? c : a.Offset.CompareTo(b.Offset),
                _ => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var c and not 0 ? c : string.CompareOrdinal(a.Tag, b.Tag),
            };
            matched.Sort(desc ? (a, b) => cmp(b, a) : cmp);
            ordered = matched;
        }
        ct.ThrowIfCancellationRequested();

        folderRows.AddRange(ordered.Take(room).Select(e => AnnotateFavorite(RowItem.ForEntry(e))));
        return (folderRows, total);
    }

    public static string? CategoryKeyOf(RowItem row) =>
        row.Entry is { } e ? e.Category.ToString()
        : row.Texture is not null ? TagVisibilitySettings.TexturesCategoryKey
        : row.IsFolder ? TagVisibilitySettings.FoldersCategoryKey
        : null;

    public HashSet<string>? GetKeysForCategory(string? categoryKey)
    {
        if (string.IsNullOrEmpty(categoryKey))
            return null;

        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (categoryKey.Equals(TagVisibilitySettings.TexturesCategoryKey, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var store in _stores)
                foreach (var t in store.Textures)
                    keys.Add(FavoritesStore.KeyOf(store, t, FolderPath));
            return keys;
        }

        if (categoryKey.Equals(TagVisibilitySettings.FoldersCategoryKey, StringComparison.OrdinalIgnoreCase))
        {
            void CollectFolders(TreeNode n)
            {
                keys.Add(n.Path);
                foreach (var c in n.Children)
                    CollectFolders(c);
            }
            foreach (var root in Roots)
                CollectFolders(root);
            return keys;
        }

        if (Enum.TryParse<AssetCategory>(categoryKey, ignoreCase: true, out var cat))
        {
            foreach (var e in _all)
                if (e.Category == cat)
                    keys.Add(FavoritesStore.KeyOf(e));
        }
        return keys;
    }

    private RowItem AnnotateFavorite(RowItem row)
    {
        var catKey = CategoryKeyOf(row);
        bool catEnabled = catKey is null || TagVisibility.IsCategoryEnabled(catKey);
        bool showNames = TagVisibility.ShowCustomNames && catEnabled;
        bool showColors = TagVisibility.ShowColorTags && catEnabled;

        var annotated = row;
        if (FavoritesStore.TryGet(row.FavoriteKey) is { } fav)
            annotated = row.WithFavorite(showNames ? fav : fav with { Label = row.Name });
        else if (showNames && FavoritesStore.GetLabel(row.FavoriteKey) is { } lbl)
            annotated = row.WithCustomLabel(lbl);

        return showColors && FavoritesStore.GetColor(annotated.FavoriteKey) is { } col
            ? annotated.WithTagColor(col)
            : annotated;
    }

    public void Open(RowItem? row, IReadOnlyList<RowItem>? siblingSource = null)
    {
        if (row is null) return;
        if (row.Folder is { } f)
        {
            Navigate(f);
            return;
        }
        if (row.Entry is null && row.Texture is null)
        {
            Status = "Load the index or open the matching game folder to preview this favorite.";
            return;
        }
        if (row.Entry?.Kind == ResourceKind.Audio)
            AudioPreview.Stop();
        var source = siblingSource ?? Rows;
        var siblings = source.Where(r => !r.IsFolder && (r.Entry is not null || r.Texture is not null)).ToList();
        int index = siblings.IndexOf(row);
        var vm = new PreviewViewModel(row, FolderPath, GetCatalogAsync, ModelEntries, siblings, index, FavoritesStore);
        ViewerRequested?.Invoke(vm);
        _ = vm.LoadAsync();
    }

    public void SetCustomLabel(RowItem row, string? label)
    {
        var key = FavoritesStore.KeyOf(row, FolderPath);
        if (string.IsNullOrEmpty(key)) return;
        var clean = string.IsNullOrWhiteSpace(label) || label.Trim().Equals(row.Name, StringComparison.Ordinal) ? null : label.Trim();
        if (clean is not null)
        {
            int next = FavoritesStore.NextNumberForBase(clean, new HashSet<string>(StringComparer.Ordinal) { key });
            if (next > 1)
                clean = $"{clean} ({next})";
        }
        ApplyLabelsAndColorsCore([row], [(key, clean)], null, touchedFolders: false);
        Status = clean is null ? $"Cleared custom name for {row.Name}" : $"Renamed {row.Name} -> {clean}";
    }

    public void BatchSetCustomLabels(IReadOnlyList<RowItem> rows, string? baseName)
    {
        if (rows.Count == 0) return;
        _suppressFavoritesRefresh = true;
        try
        {
            var (pairs, count, start, cleanBase, touchedFolders) = BuildRenameUpdates(rows, baseName, forceNumberSingle: false);
            if (count == 0) return;
            ApplyLabelsAndColorsCore(rows, pairs, null, touchedFolders);
            Status = cleanBase is null
                ? $"Cleared custom names for {count:N0} items."
                : count == 1 && start == 1
                    ? $"Renamed -> {cleanBase}"
                    : $"Renamed {count:N0} items as '{cleanBase} ({start}..{start + count - 1})'.";
        }
        finally
        {
            _suppressFavoritesRefresh = false;
        }
    }

    public void BatchSetColor(IReadOnlyList<RowItem> rows, string? hexColor)
    {
        if (rows.Count == 0) return;
        var clean = string.IsNullOrWhiteSpace(hexColor) ? null : hexColor.Trim();
        var (pairs, touchedFolders) = BuildColorUpdates(rows, clean);
        if (pairs.Count == 0) return;
        ApplyLabelsAndColorsCore(rows, null, pairs, touchedFolders);
        Status = clean is null
            ? $"Cleared color on {pairs.Count:N0} item(s)."
            : $"Applied color to {pairs.Count:N0} item(s).";
    }

    public void ApplyPreset(IReadOnlyList<RowItem> rows, TagPreset preset)
    {
        if (rows.Count == 0) return;
        _suppressFavoritesRefresh = true;
        try
        {
            List<(string Key, string? Label)>? labelPairs = null;
            List<(string Key, string? HexColor)>? colorPairs = null;
            bool touchedFolders = false;

            if (!string.IsNullOrWhiteSpace(preset.RenamePattern))
            {
                var (pairs, _, _, _, folders) = BuildRenameUpdates(rows, preset.RenamePattern, forceNumberSingle: false);
                labelPairs = pairs;
                touchedFolders |= folders;
            }
            if (preset.ColorHex == PresetStore.ClearColorToken)
            {
                var (pairs, folders) = BuildColorUpdates(rows, null);
                colorPairs = pairs;
                touchedFolders |= folders;
            }
            else if (!string.IsNullOrEmpty(preset.ColorHex))
            {
                var (pairs, folders) = BuildColorUpdates(rows, preset.ColorHex);
                colorPairs = pairs;
                touchedFolders |= folders;
            }

            ApplyLabelsAndColorsCore(rows, labelPairs, colorPairs, touchedFolders);
            Status = $"Applied preset '{preset.Name}' to {rows.Count} item(s).";
        }
        finally
        {
            _suppressFavoritesRefresh = false;
        }
    }

    private (List<(string Key, string? Label)> Pairs, int Count, int Start, string? CleanBase, bool TouchedFolders)
        BuildRenameUpdates(IReadOnlyList<RowItem> rows, string? baseName, bool forceNumberSingle)
    {
        var ordered = rows.OrderBy(r => Rows.IndexOf(r)).ToList();
        var cleanBase = string.IsNullOrWhiteSpace(baseName) ? null : baseName.Trim();

        var excludeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in ordered)
        {
            var key = row.Folder is { } folder ? folder.Path : FavoritesStore.KeyOf(row, FolderPath);
            if (!string.IsNullOrEmpty(key))
                excludeKeys.Add(key);
        }

        int start = cleanBase is null ? 1 : FavoritesStore.NextNumberForBase(cleanBase, excludeKeys);
        var pairs = new List<(string Key, string? Label)>(ordered.Count);
        int count = 0;
        bool touchedFolders = false;

        foreach (var row in ordered)
        {
            int num = start + count;
            string? targetLabel = cleanBase is null
                ? null
                : (ordered.Count == 1 && !forceNumberSingle && num == 1 ? cleanBase : $"{cleanBase} ({num})");

            if (row.Folder is { } folder)
            {
                count++;
                touchedFolders = true;
                FavoritesStore.SetNote(folder.Path, targetLabel);
                folder.Note = TagVisibility.ShowCustomNames && TagVisibility.IsCategoryEnabled(TagVisibilitySettings.FoldersCategoryKey)
                    ? FavoritesStore.GetNote(folder.Path)
                    : null;
                continue;
            }
            var key = FavoritesStore.KeyOf(row, FolderPath);
            if (string.IsNullOrEmpty(key)) continue;
            count++;
            pairs.Add((key, targetLabel));
        }

        return (pairs, count, start, cleanBase, touchedFolders);
    }

    private (List<(string Key, string? HexColor)> Pairs, bool TouchedFolders) BuildColorUpdates(IReadOnlyList<RowItem> rows, string? cleanHex)
    {
        var pairs = new List<(string Key, string? HexColor)>(rows.Count);
        bool touchedFolders = false;
        foreach (var row in rows)
        {
            var key = row.Folder is { } folder ? folder.Path : FavoritesStore.KeyOf(row, FolderPath);
            if (row.Folder is not null) touchedFolders = true;
            if (!string.IsNullOrEmpty(key))
                pairs.Add((key, cleanHex));
        }
        return (pairs, touchedFolders);
    }

    private void ApplyLabelsAndColorsCore(
        IReadOnlyList<RowItem> targetRows,
        IReadOnlyList<(string Key, string? Label)>? labelPairs,
        IReadOnlyList<(string Key, string? HexColor)>? colorPairs,
        bool touchedFolders)
    {
        var affectedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in targetRows)
        {
            var key = row.Folder is { } folder ? folder.Path : FavoritesStore.KeyOf(row, FolderPath);
            if (!string.IsNullOrEmpty(key))
                affectedKeys.Add(key);
        }

        _suppressFavoritesRefresh = true;
        try
        {
            FavoritesStore.SetLabelsAndColorsBatch(labelPairs, colorPairs);
        }
        finally
        {
            _suppressFavoritesRefresh = false;
        }

        _favoritesRoot.Count = FavoritesStore.Count;
        RefreshRowTagsInPlace(affectedKeys, touchedFolders);
    }

    private void RefreshRowTagsInPlace(IReadOnlySet<string> affectedKeys, bool touchedFolders)
    {
        if (affectedKeys.Count == 0) return;

        void UpdateRow(RowItem row)
        {
            var key = row.Folder is { } f ? f.Path : row.FavoriteKey;
            if (string.IsNullOrEmpty(key) || !affectedKeys.Contains(key))
                return;

            var catKey = CategoryKeyOf(row);
            bool catEnabled = catKey is null || TagVisibility.IsCategoryEnabled(catKey);
            bool showNames = TagVisibility.ShowCustomNames && catEnabled;
            bool showColors = TagVisibility.ShowColorTags && catEnabled;

            if (row.Folder is { } folder)
            {
                row.FavoriteLabel = showNames ? FavoritesStore.GetNote(folder.Path) : null;
            }
            else if (FavoritesStore.TryGet(key) is { } fav)
            {
                row.IsFavorite = true;
                row.FavoriteLabel = showNames ? fav.Label : null;
            }
            else
            {
                row.FavoriteLabel = showNames ? FavoritesStore.GetLabel(key) : null;
            }

            row.TagColor = showColors ? FavoritesStore.GetColor(key) : null;
        }

        foreach (var r in Rows)
            UpdateRow(r);
        foreach (var r in _unfilteredRows)
            UpdateRow(r);
        AudioLibrary.RefreshTagsInPlace();
        Radio.RefreshTagsInPlace();
        Models.RefreshAnnotations();
        Textures.RefreshAnnotations();
        if (touchedFolders)
            ApplyNotesToTree();
        if (IsFavoritesMode)
            Favorites.Refresh();
    }

    public void SetFavorite(RowItem row, string label)
    {
        var key = FavoritesStore.KeyOf(row, FolderPath);
        if (string.IsNullOrEmpty(key)) return;
        var finalLabel = string.IsNullOrWhiteSpace(label) ? row.Name : label.Trim();
        FavoritesStore.Set(new FavoriteEntry(key, finalLabel, row.Name, row.Type, row.Size, row.Location));
        Status = $"Saved favorite: {finalLabel}";
    }

    public void RemoveFavorite(RowItem row)
    {
        var key = FavoritesStore.KeyOf(row, FolderPath);
        if (FavoritesStore.Remove(key))
            Status = $"Removed favorite: {row.FavoriteLabel ?? row.Name}";
    }

    private ModelLookup? _modelEntries;
    private List<IndexEntry>? _modelEntriesSource;
    private readonly Lock _modelEntriesGate = new();

    public ModelLookup ModelEntries()
    {
        lock (_modelEntriesGate)
        {
            var source = _all;
            if (_modelEntries is { } cached && ReferenceEquals(_modelEntriesSource, source))
                return cached;
            var map = ModelLookup.Build(source);
            _modelEntries = map;
            _modelEntriesSource = source;
            return map;
        }
    }

    public void OpenByName(string name)
    {
        var hit = _all.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && Categorizer.IsModel(e.Category))
            ?? _all.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hit is null)
        {
            Status = $"'{name}' is not in the index.";
            return;
        }
        Open(RowItem.ForEntry(hit));
    }

    public void ShowProperties(RowItem? row)
    {
        if (row?.Folder is not { Kind: NodeKind.Archive, Archive: { } rel }) return;
        try
        {
            var a = ArchiveEntry.FromFile(Path.Combine(FolderPath, rel), FolderPath);
            int indexed = row.Folder.Count;
            var text =
                $"Archive        {a.RelativePath}\n" +
                $"Size           {RowItem.FormatSize((ulong)new FileInfo(a.FullPath).Length)}\n" +
                $"Entries (TOC)  {a.Count:N0}\n" +
                $"Indexed        {(indexed >= 0 ? indexed.ToString("N0") : "not indexed")}\n" +
                $"Shape          {a.ShapeText}\n" +
                $"Key id         {a.KeyIdHex}\n" +
                $"TOC hash       {a.TocHashHex}\n" +
                $"TOC end        0x{a.TocEnd:x}\n" +
                $"Names size     {a.NamesSize:N0}\n" +
                $"Layout ok      {a.LayoutOk}\n" +
                $"TOC            encrypted";
            var vm = new PreviewViewModel(row, FolderPath, GetCatalogAsync);
            vm.ShowText("Archive properties", text);
            ViewerRequested?.Invoke(vm);
        }
        catch (Exception ex)
        {
            Status = $"Cannot read archive header: {ex.Message}";
        }
    }

    public void LoadHashNames(string filePath)
    {
        try
        {
            var (added, total) = HashNamesStore.ImportFile(filePath);
            Refresh();
            Favorites.Refresh();
            Status = $"Loaded {added:N0} hash name(s) from {Path.GetFileName(filePath)} ({total:N0} total).";
        }
        catch (Exception ex)
        {
            Status = $"Failed to load hash names: {ex.Message}";
        }
    }

    public async Task BatchExportConvertedAsync(List<RowItem> rows, string outDir)
    {
        var files = rows.Where(r => !r.IsFolder).ToList();
        if (files.Count == 0)
        {
            Status = "Select one or more files to export.";
            return;
        }
        IsBusy = true;
        int ok = 0, failed = 0;
        var root = FolderPath;
        bool needsCatalog = files.Any(r => r.Entry is { } e && Categorizer.IsModel(e.Category));
        TextureCatalog? catalog = needsCatalog ? await GetCatalogAsync() : null;
        IProgress<string> progress = new Progress<string>(s => Status = s);
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(outDir);
                for (int idx = 0; idx < files.Count; idx++)
                {
                    var r = files[idx];
                    try
                    {
                        if (r.Texture is { } t && r.Store is { } s)
                        {
                            var d = TtpfDecoder.Decode(s, t);
                            var stem = SafeName(HashNamesStore.TryGet(t.HashHex) ?? t.HashHex);
                            Png.Write(Path.Combine(outDir, stem + ".png"), d.Rgba, d.Width, d.Height);
                            ok++;
                        }
                        else if (r.Entry is { } e)
                        {
                            var archivePath = Path.Combine(root, e.Archive);
                            var stem = SafeName(e.Display);

                            if (e.Kind == ResourceKind.Audio)
                            {
                                var data = RageResource.ReadAll(archivePath, e.ToCarved());
                                var tracks = AwcDecoder.Decode(data);
                                if (tracks.Count > 0)
                                {
                                    for (int ti = 0; ti < tracks.Count; ti++)
                                    {
                                        var name = tracks.Count == 1 ? $"{stem}.wav" : $"{stem}_track{ti:D2}.wav";
                                        using var fs = File.Create(Path.Combine(outDir, name));
                                        AwcDecoder.WriteWav(fs, tracks[ti]);
                                        ok++;
                                    }
                                }
                                else
                                {
                                    File.WriteAllBytes(Path.Combine(outDir, AppendExtensionIfMissing(stem, ".awc")), data);
                                    ok++;
                                }
                            }
                            else if (Categorizer.IsModel(e.Category))
                            {
                                var res = RageResource.Load(archivePath, e.ToCarved(), withGfx: true);
                                var meshes = Drawable.ExtractMeshes(res, catalog);
                                if (meshes.Count > 0)
                                {
                                    GltfExport.WriteGlb(meshes, Path.Combine(outDir, stem + ".glb"));
                                }
                                else
                                {
                                    var data = RageResource.ReadAll(archivePath, e.ToCarved());
                                    File.WriteAllBytes(Path.Combine(outDir, AppendExtensionIfMissing(stem, RawExtension(e))), data);
                                }
                                ok++;
                            }
                            else
                            {
                                var data = RageResource.ReadAll(archivePath, e.ToCarved());
                                File.WriteAllBytes(Path.Combine(outDir, AppendExtensionIfMissing(stem, RawExtension(e))), data);
                                ok++;
                            }
                        }
                    }
                    catch
                    {
                        failed++;
                    }
                    if ((idx + 1) % 25 == 0 || idx + 1 == files.Count)
                        progress.Report($"Batch exporting... {idx + 1:N0}/{files.Count:N0} ({ok:N0} exported, {failed:N0} failed)");
                }
            });
            Status = $"Batch exported {ok:N0} file(s) to {outDir}" + (failed > 0 ? $" ({failed:N0} failed)" : string.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string AppendExtensionIfMissing(string stem, string ext) =>
        stem.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? stem : stem + ext;

    public async Task ExtractRawAsync(IReadOnlyList<RowItem> rows, string outDir)
    {
        var files = rows.Where(r => !r.IsFolder).ToList();
        if (files.Count == 0)
        {
            Status = "Select one or more files to extract.";
            return;
        }
        IsBusy = true;
        int ok = 0, failed = 0;
        var root = FolderPath;
        try
        {
            await Task.Run(() =>
            {
                foreach (var r in files)
                {
                    try
                    {
                        if (r.Entry is { } e)
                        {
                            var data = RageResource.ReadAll(Path.Combine(root, e.Archive), e.ToCarved());
                            File.WriteAllBytes(Path.Combine(outDir, SafeName(e.Display) + RawExtension(e)), data);
                        }
                        else if (r.Texture is { } t && r.Store is { } s)
                        {
                            var d = TtpfDecoder.Decode(s, t);
                            Png.Write(Path.Combine(outDir, t.HashHex + ".png"), d.Rgba, d.Width, d.Height);
                        }
                        ok++;
                    }
                    catch
                    {
                        failed++;
                    }
                }
            });
            Status = $"Extracted {ok} file(s) to {outDir}" + (failed > 0 ? $" ({failed} failed)" : string.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportAllTexturesAsync(string outDir)
    {
        try
        {
            await ExportAllTexturesCoreAsync(outDir);
        }
        catch (Exception ex)
        {
            Status = $"Texture export failed: {ex.Message}";
            IsBusy = false;
        }
    }

    private async Task ExportAllTexturesCoreAsync(string outDir)
    {
        var catalog = await GetCatalogAsync();
        IsBusy = true;
        IProgress<string> progress = new Progress<string>(s => Status = s);
        var root = FolderPath;
        try
        {
            await Task.Run(() =>
            {
                int done = 0, ok = 0, failed = 0;
                int total = catalog.Stores.Sum(s => s.Textures.Count);
                foreach (var store in catalog.Stores)
                {
                    var rel = Path.GetRelativePath(root, store.Path);
                    var dir = Path.Combine(outDir, Path.ChangeExtension(rel, null));
                    Directory.CreateDirectory(dir);
                    foreach (var t in store.Textures)
                    {
                        done++;
                        var png = Path.Combine(dir, t.HashHex + ".png");
                        try
                        {
                            if (!File.Exists(png))
                            {
                                var d = TtpfDecoder.Decode(store, t);
                                Png.Write(png, d.Rgba, d.Width, d.Height);
                            }
                            ok++;
                        }
                        catch
                        {
                            failed++;
                        }
                        if (done % 200 == 0)
                            progress.Report($"Exporting textures... {done:N0}/{total:N0} ({failed:N0} failed)");
                    }
                }
                progress.Report($"Exported {ok:N0} textures ({failed:N0} failed) to {outDir}");
            });
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportAllTexturesFromStoreAsync(TtpfStore store, string outDir)
    {
        if (store.Textures.Count == 0)
        {
            Status = $"{Path.GetFileName(store.Path)} has no textures.";
            return;
        }

        IsBusy = true;
        int ok = 0, failed = 0;
        IProgress<string> progress = new Progress<string>(s => Status = s);
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(outDir);
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int idx = 0; idx < store.Textures.Count; idx++)
                {
                    var t = store.Textures[idx];
                    try
                    {
                        string stem = SafeName(HashNamesStore.TryGet(t.HashHex) ?? t.HashHex);
                        if (stem.Length == 0) stem = $"tex_{t.Virt:x}";
                        if (!usedNames.Add(stem)) stem = $"{stem}_{t.Virt:x}";
                        var decoded = TtpfDecoder.Decode(store, t);
                        Png.Write(Path.Combine(outDir, stem + ".png"), decoded.Rgba, decoded.Width, decoded.Height);
                        ok++;
                    }
                    catch
                    {
                        failed++;
                    }
                    if ((idx + 1) % 50 == 0 || idx + 1 == store.Textures.Count)
                        progress.Report($"Exporting textures... {idx + 1:N0}/{store.Textures.Count:N0} ({ok:N0} file(s), {failed:N0} failed)");
                }
            });
            Status = $"Exported {ok:N0} texture file(s) from {Path.GetFileName(store.Path)}"
                + (failed > 0 ? $" ({failed:N0} failed)" : string.Empty) + $" to {outDir}";
        }
        catch (Exception ex)
        {
            Status = $"Texture store export failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string SafeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }

    public async Task ExportAllAudioFromArchiveAsync(string archive, string outDir)
    {
        var entries = _all
            .Where(e => e.Category == AssetCategory.Audio
                && e.Archive.Equals(archive, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Offset)
            .ToList();
        if (entries.Count == 0)
        {
            Status = $"No audio entries found in {archive}.";
            return;
        }

        IsBusy = true;
        int ok = 0, failed = 0, awc = 0;
        var root = FolderPath;
        IProgress<string> progress = new Progress<string>(s => Status = s);
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(outDir);
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int idx = 0; idx < entries.Count; idx++)
                {
                    var e = entries[idx];
                    try
                    {
                        var data = RageResource.ReadAll(Path.Combine(root, e.Archive), e.ToCarved());
                        var tracks = AwcDecoder.Decode(data);
                        string stem = SafeName(e.Display);
                        if (stem.Length == 0) stem = $"awc_{e.Offset:x}";
                        if (!usedNames.Add(stem)) stem = $"{stem}_{e.Offset:x}";
                        awc++;
                        if (tracks.Count > 0)
                        {
                            for (int ti = 0; ti < tracks.Count; ti++)
                            {
                                string name = tracks.Count == 1 ? $"{stem}.wav" : $"{stem}_track{ti:D2}.wav";
                                using var fs = File.Create(Path.Combine(outDir, name));
                                AwcDecoder.WriteWav(fs, tracks[ti]);
                                ok++;
                            }
                        }
                        else
                        {
                            File.WriteAllBytes(Path.Combine(outDir, AppendExtensionIfMissing(stem, ".awc")), data);
                            ok++;
                        }
                    }
                    catch
                    {
                        failed++;
                    }
                    if ((idx + 1) % 25 == 0 || idx + 1 == entries.Count)
                        progress.Report($"Exporting audio... {idx + 1:N0}/{entries.Count:N0} ({ok:N0} file(s), {failed:N0} failed)");
                }
            });
            Status = $"Exported {ok:N0} audio file(s) from {awc:N0} AWC(s) in {archive}"
                + (failed > 0 ? $" ({failed:N0} failed)" : string.Empty) + $" to {outDir}";
        }
        catch (Exception ex)
        {
            Status = $"Audio archive export failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportAllTexturesFromArchiveAsync(string archive, string outDir)
    {
        var entries = _all
            .Where(e => e.Archive.Equals(archive, StringComparison.OrdinalIgnoreCase)
                && e.Category is AssetCategory.TextureDicts or AssetCategory.Resources)
            .OrderBy(e => e.Offset)
            .ToList();
        if (entries.Count == 0)
        {
            Status = $"No texture resources found in {archive}.";
            return;
        }

        IsBusy = true;
        int ok = 0, failed = 0;
        var root = FolderPath;
        IProgress<string> progress = new Progress<string>(s => Status = s);
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(outDir);
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int idx = 0; idx < entries.Count; idx++)
                {
                    var e = entries[idx];
                    try
                    {
                        string stem = SafeName(e.Display);
                        if (stem.Length == 0) stem = $"tex_{e.Offset:x}";
                        if (!usedNames.Add(stem)) stem = $"{stem}_{e.Offset:x}";
                        string archivePath = Path.Combine(root, e.Archive);

                        if (e.Kind is ResourceKind.Dds or ResourceKind.Png)
                        {
                            var raw = RageResource.ReadAll(archivePath, e.ToCarved());
                            string ext = e.Kind == ResourceKind.Png ? ".png" : ".dds";
                            File.WriteAllBytes(Path.Combine(outDir, AppendExtensionIfMissing(stem, ext)), raw);
                            ok++;
                        }
                        else
                        {
                            var res = RageResource.Load(archivePath, e.ToCarved(), withGfx: true);
                            var dict = TextureDictionary.Read(res);
                            foreach (var pair in dict)
                            {
                                var decoded = pair.Value.Decode();
                                if (decoded is not { } texture) continue;
                                string name = SafeName(pair.Value.Name);
                                if (name.Length == 0) name = $"{stem}_{pair.Key:x}";
                                if (!usedNames.Add(name)) name = $"{name}_{pair.Key:x}";
                                Png.Write(Path.Combine(outDir, name + ".png"), texture.Rgba, texture.Width, texture.Height);
                                ok++;
                            }
                        }
                    }
                    catch
                    {
                        failed++;
                    }
                    if ((idx + 1) % 50 == 0 || idx + 1 == entries.Count)
                        progress.Report($"Exporting textures... {idx + 1:N0}/{entries.Count:N0} ({ok:N0} file(s), {failed:N0} failed)");
                }
            });
            Status = $"Exported {ok:N0} texture file(s) from {archive}"
                + (failed > 0 ? $" ({failed:N0} failed)" : string.Empty) + $" to {outDir}";
        }
        catch (Exception ex)
        {
            Status = $"Texture archive export failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string RawExtension(IndexEntry e) => e.Kind switch
    {
        ResourceKind.Audio => ".awc",
        ResourceKind.Video => ".bk2",
        ResourceKind.Xml => ".xml",
        ResourceKind.Text => ".txt",
        ResourceKind.Png => ".png",
        ResourceKind.Dds => ".dds",
        ResourceKind.Shader => ".psocache",
        _ => ".bin",
    };

    public string PathOf(RowItem row) => row.Entry is { } e
        ? $"{e.Archive}@0x{e.Offset:x}/{e.Display}"
        : row.Store is { } s ? $"{Path.GetRelativePath(FolderPath, s.Path)}/{row.Name}" : row.Folder?.Path ?? row.Name;

    public void Dispose()
    {
        FavoritesStore.Changed -= OnFavoritesChanged;
        TagVisibility.Changed -= OnTagVisibilityChanged;
        Thumbnails.Dispose();
        AudioPreview.Dispose();
        ModelPreview.Dispose();
        AudioLibrary.Dispose();
        Radio.Dispose();
        Models.Dispose();
        Textures.Dispose();
        World.Dispose();
        Peds.Dispose();
        _rowsCts?.Cancel();
        _rowsCts?.Dispose();
        _indexCts?.Cancel();
    }
}
