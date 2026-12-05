/* RAGEFORGE - Inline Audio Preview View Model */

using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RageForge.Core.Audio;
using RageForge.Core.Carve;
using RageForge.Gui.Audio;
using RageForge.Gui.Models;

namespace RageForge.Gui.ViewModels;

public sealed partial class AudioPreviewViewModel : ViewModelBase, IDisposable
{
    private static readonly string VolumePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "volume.txt");

    private readonly Func<string> _gameRoot;
    private readonly FavoritesStore _favorites;
    private readonly Action<string> _status;
    private readonly AudioPlayer _player = new();
    private readonly Avalonia.Threading.DispatcherTimer _timer;
    private RadioTranscriptStore _radioTranscripts = RadioTranscriptStore.Empty;
    private RadioCatalogData? _radioCatalog;
    private RadioTranscriptEntry? _currentAudioTranscript;
    private CancellationTokenSource? _loadCts;
    private bool _loadingVolume;
    private bool _disposed;
    private int _playGeneration;
    private bool _suppressTrackAutoPlay;

    public AudioPreviewViewModel(Func<string> gameRoot, FavoritesStore favorites, Action<string> status)
    {
        _gameRoot = gameRoot;
        _favorites = favorites;
        _status = status;
        _radioTranscripts = RadioTranscriptStore.Shared;
        _radioCatalog = RadioCatalogStore.Get();
        LoadSavedVolume();
        _favorites.Changed += OnFavoritesChanged;
        ToolPaths.Changed += OnToolPathsChanged;
        TagPackOverlayStore.Shared.Changed += OnTagPacksChanged;
        RadioTranscriptStore.Changed += OnRadioTranscriptsChanged;
        RadioCatalogStore.Changed += OnRadioCatalogChanged;
        _player.Stopped += () =>
        {
            int gen = Volatile.Read(ref _playGeneration);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPlaybackFinished(gen));
        };
        _timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            if (IsPlaying)
                PositionSeconds = Math.Clamp(_player.PlaybackPositionSeconds ?? _player.Position.TotalSeconds, 0, Math.Max(0, DurationSeconds));
        };
    }

    public ObservableCollection<AudioTrack> Tracks { get; } = [];

    public Func<uint, AudioTrackLabel?>? TrackLabeler { get; set; }

    public event Action? TrackEnded;
    public event Action? UserStopped;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _info = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentAudio))]
    private AudioTrack? _selectedTrack;

    public DecodedAudio? CurrentAudio => SelectedTrack?.Audio;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop), nameof(PlayPauseLabel), nameof(PlayPauseGlyph))]
    private bool _isPlaying;

    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";
    public string PlayPauseGlyph => IsPlaying ? "\uE769" : "\uE768";
    [ObservableProperty] private bool _autoPlay;
    [ObservableProperty] private bool _autoPlayOnSelect;
    [ObservableProperty] private RowItem? _currentRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAudioMode))]
    private bool _isVideoMode;

    public bool IsAudioMode => !IsVideoMode;

    [ObservableProperty] private string _videoMetadata = string.Empty;

    private RageForge.Core.Video.VideoTranscriptEntry? _currentTranscript;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoTranscript), nameof(VideoTranscriptBadge), nameof(VideoTranscriptKeywords), nameof(HasVideoTranscriptTranslation), nameof(VideoTranscriptDisplayText), nameof(OriginalTranscriptButtonText))]
    private bool _hasTranscriptData;

    [ObservableProperty]
    private bool _isTranscriptExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoTranscriptDisplayText), nameof(OriginalTranscriptButtonText))]
    private bool _showOriginalTranscript;

    public bool HasVideoTranscript => _currentTranscript is { HasSpeech: true } t && !string.IsNullOrWhiteSpace(t.PrimaryEnglishText);

    public bool HasVideoTranscriptTranslation => _currentTranscript?.HasEnglishTranslation == true;

    public string OriginalTranscriptButtonText => ShowOriginalTranscript
        ? "Show English"
        : $"Original ({(_currentTranscript?.DetectedLanguage ?? "").ToUpperInvariant()})";

    public string VideoTranscriptBadge
    {
        get
        {
            if (_currentTranscript is not { } t) return string.Empty;
            if (!t.HasSpeech) return t.HasAudio ? "No speech detected" : "No audio track";
            string lang = t.DetectedLanguage.ToUpperInvariant();
            string langTag = t.HasEnglishTranslation ? $"{lang} -> EN" : lang;
            return $"Transcript ({langTag} · {t.WordCount:N0} words)";
        }
    }

    public string VideoTranscriptKeywords =>
        _currentTranscript is { Keywords.Count: > 0 } t
            ? "Keywords: " + string.Join(", ", t.Keywords.Take(10))
            : string.Empty;

    public string VideoTranscriptDisplayText
    {
        get
        {
            if (_currentTranscript is not { } t || !t.HasSpeech)
                return string.Empty;
            return ShowOriginalTranscript && t.HasEnglishTranslation
                ? t.Transcript
                : t.PrimaryEnglishText;
        }
    }

    [RelayCommand]
    private void ToggleOriginalTranscript()
    {
        if (HasVideoTranscriptTranslation)
            ShowOriginalTranscript = !ShowOriginalTranscript;
    }

    private ulong _currentVideoOffset;

    private void OnTagPacksChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (IsVideoMode && _currentVideoOffset != 0)
            UpdateVideoTranscript(_currentVideoOffset);
    });

    private void UpdateVideoTranscript(ulong offset)
    {
        _currentVideoOffset = offset;
        if (offset == 0)
        {
            _currentTranscript = null;
        }
        else if (TagPackOverlayStore.Shared.HasAnyTranscriptPack)
        {
            _currentTranscript = TagPackOverlayStore.Shared.GetTranscript(offset);
        }
        else
        {
            _currentTranscript = RageForge.Core.Video.VideoTranscriptStore.Shared.TryGetByOffset(offset);
        }
        ShowOriginalTranscript = false;
        HasTranscriptData = _currentTranscript is not null;
        OnPropertyChanged(nameof(HasVideoTranscript));
        OnPropertyChanged(nameof(VideoTranscriptBadge));
        OnPropertyChanged(nameof(VideoTranscriptKeywords));
        OnPropertyChanged(nameof(HasVideoTranscriptTranslation));
        OnPropertyChanged(nameof(VideoTranscriptDisplayText));
        OnPropertyChanged(nameof(OriginalTranscriptButtonText));
    }

    [ObservableProperty]
    private bool _isAudioTranscriptExpanded;

    public bool HasAudioTranscript => _currentAudioTranscript is { HasText: true };

    public string AudioTranscriptBadge
    {
        get
        {
            if (_currentAudioTranscript is not { } t) return string.Empty;
            string station = string.IsNullOrWhiteSpace(t.Station) ? "Radio" : t.Station;
            string kind = string.IsNullOrWhiteSpace(t.CatalogKind) ? "clip" : t.CatalogKind;
            return $"Transcript ({station} · {kind} · {t.WordCount:N0} words)";
        }
    }

    public string AudioTranscriptText => _currentAudioTranscript?.Transcript ?? string.Empty;

    public string AudioTranscriptShortTitle =>
        _currentAudioTranscript is { } t && !string.IsNullOrWhiteSpace(t.ShortTitle) ? t.ShortTitle : string.Empty;

    public bool HasAudioTranscriptShortTitle => AudioTranscriptShortTitle.Length > 0;

    private void UpdateAudioTranscript(ulong offset)
    {
        var entry = offset == 0 ? null : _radioTranscripts.TryGetByOffset(offset);
        _currentAudioTranscript = entry is { HasText: true } ? entry : null;
        OnPropertyChanged(nameof(HasAudioTranscript));
        OnPropertyChanged(nameof(AudioTranscriptBadge));
        OnPropertyChanged(nameof(AudioTranscriptText));
        OnPropertyChanged(nameof(AudioTranscriptShortTitle));
        OnPropertyChanged(nameof(HasAudioTranscriptShortTitle));
    }

    private void OnRadioTranscriptsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _radioTranscripts = RadioTranscriptStore.Shared;
        UpdateAudioTranscript(IsAudioMode ? CurrentRow?.Entry?.Offset ?? 0 : 0);
    });

    private void OnRadioCatalogChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _radioCatalog = RadioCatalogStore.Get();
        UpdateFavoriteState();
        RefreshTrackLabels();
    });

    public string RadVideoStatus => ToolPaths.FindRadVideo() is { } p
        ? $"Decoder: {Path.GetFileName(p)}"
        : "Decoder: Not Set";

    public string RadVideoFullPath => ToolPaths.FindRadVideo()
        ?? "Install RAD Video Tools first, then click 'Set radvideo64.exe...' to select the installed radvideo64.exe.";

    private void OnToolPathsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        OnPropertyChanged(nameof(RadVideoStatus));
        OnPropertyChanged(nameof(RadVideoFullPath));
    });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText), nameof(CanStop), nameof(ProgressRatio))]
    private double _positionSeconds;

    public bool CanStop => IsPlaying || PositionSeconds > 0.01;

    public double ProgressRatio => DurationSeconds > 0 ? Math.Clamp(PositionSeconds / DurationSeconds, 0, 1) : 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText), nameof(ProgressRatio))]
    private double _durationSeconds;

    public string TimeText => $"{FormatTime(PositionSeconds)} / {FormatTime(DurationSeconds)}";

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return "00:00";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    partial void OnSelectedTrackChanged(AudioTrack? value)
    {
        PositionSeconds = 0;
        if (value is null)
        {
            DurationSeconds = 0;
            return;
        }
        var a = value.Audio;
        DurationSeconds = a.SampleRate > 0 && a.Channels > 0
            ? (double)a.Samples.Length / (a.SampleRate * a.Channels)
            : 0;
        if (!_suppressTrackAutoPlay && (IsPlaying || AutoPlayOnSelect))
            Play();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteGlyph), nameof(FavoriteTip))]
    private bool _isFavorite;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteTip))]
    private string _favoriteLabel = string.Empty;

    public string FavoriteGlyph => IsFavorite ? "\uE735" : "\uE734";
    public string FavoriteTip => IsFavorite
        ? $"Favorite: {FavoriteLabel} (click to edit)"
        : "Add to Favorites";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeText), nameof(VolumeGlyph))]
    private double _volumePercent = 80;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeText), nameof(VolumeGlyph))]
    private bool _isMuted;

    public string VolumeText => IsMuted ? "Mute" : $"{Math.Round(VolumePercent):0}%";
    public string VolumeGlyph => IsMuted || VolumePercent < 0.5 ? "\uE74F" : "\uE767";

    [RelayCommand]
    public void ToggleMute() => IsMuted = !IsMuted;

    partial void OnVolumePercentChanged(double value)
    {
        var clamped = Math.Clamp(value, 0, 100);
        _player.Volume = (float)(clamped / 100.0);
        if (!_loadingVolume && IsMuted && clamped > 0.5)
            IsMuted = false;
        SaveVolume();
    }

    partial void OnIsMutedChanged(bool value)
    {
        _player.IsMuted = value;
        SaveVolume();
    }

    public void LoadRow(RowItem row)
    {
        if (row.Entry is { Kind: ResourceKind.Audio } e)
        {
            IsVideoMode = false;
            VideoMetadata = string.Empty;
            UpdateVideoTranscript(0);
            UpdateAudioTranscript(e.Offset);
            CurrentRow = row;
            IsOpen = true;
            LoadSavedVolume();
            UpdateFavoriteState();
            _ = LoadAudioAsync(row, e);
            return;
        }
        if (row.Entry is { Kind: ResourceKind.Video } ve)
        {
            IsVideoMode = true;
            CurrentRow = row;
            IsOpen = true;
            Stop();
            Tracks.Clear();
            SelectedTrack = null;
            UpdateAudioTranscript(0);
            UpdateFavoriteState();
            UpdateVideoTranscript(ve.Offset);
            _ = LoadVideoMetaAsync(row, ve);
        }
    }

    private async Task LoadVideoMetaAsync(RowItem row, RageForge.Core.Index.IndexEntry e)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;

        IsLoading = true;
        VideoMetadata = "Reading video metadata...";
        Info = RowItem.FormatSize(e.Size);

        try
        {
            await Task.Delay(80, ct);
            var path = Path.Combine(_gameRoot(), e.Archive);
            var (text, summary) = await Task.Run(() =>
            {
                var data = RageResource.ReadAll(path, e.ToCarved());
                ct.ThrowIfCancellationRequested();
                var v = RageForge.Core.Video.Bk2Info.Parse(data, (ulong)data.Length);
                var trackIds = RageForge.Core.Video.Bk2Info.ReadAudioTrackIds(data);
                if (v is { } bk)
                {
                    var meta =
                        $"Format       Bink 2 video\n" +
                        $"Resolution   {bk.Width} x {bk.Height}\n" +
                        $"Frames       {bk.Frames:N0}\n" +
                        $"Frame rate   {bk.Fps:0.##} fps\n" +
                        $"Duration     {bk.Seconds:F1} s\n" +
                        $"Size         {RowItem.FormatSize((ulong)data.Length)}" +
                        (trackIds.Length > 0 ? $"\nAudio tracks {trackIds.Length} (IDs: {string.Join(", ", trackIds)})" : string.Empty);
                    return (meta, $"{bk.Width}x{bk.Height} · {bk.Seconds:F1} s · {RowItem.FormatSize((ulong)data.Length)}");
                }
                return ("Bink 2 video (header not recognised)", RowItem.FormatSize((ulong)data.Length));
            }, ct);
            if (ct.IsCancellationRequested || _disposed || !ReferenceEquals(CurrentRow, row)) return;
            VideoMetadata = text;
            Info = summary;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                VideoMetadata = $"Failed: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoading = false;
        }
    }

    private async Task LoadAudioAsync(RowItem row, RageForge.Core.Index.IndexEntry e)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;

        Interlocked.Increment(ref _playGeneration);
        _timer.Stop();
        _player.Stop();
        IsPlaying = false;
        PositionSeconds = 0;
        DurationSeconds = 0;
        IsLoading = true;
        Tracks.Clear();
        _suppressTrackAutoPlay = true;
        try
        {
            SelectedTrack = null;
        }
        finally
        {
            _suppressTrackAutoPlay = false;
        }
        Info = "Decoding audio...";

        try
        {
            await Task.Delay(100, ct);
            var path = Path.Combine(_gameRoot(), e.Archive);
            var tracks = await Task.Run(() =>
            {
                var data = RageResource.ReadAll(path, e.ToCarved());
                ct.ThrowIfCancellationRequested();
                return AwcDecoder.Decode(data, ct);
            }, ct);
            if (ct.IsCancellationRequested || _disposed || !ReferenceEquals(CurrentRow, row)) return;

            var labeler = TrackLabeler;
            for (int i = 0; i < tracks.Count; i++)
            {
                var label = labeler?.Invoke(tracks[i].StreamId);
                string? title = label?.Title;
                string? artist = label?.Artist;
                if (string.IsNullOrWhiteSpace(title))
                    title = _radioCatalog?.ResolveStreamName(tracks[i].StreamId);
                Tracks.Add(new AudioTrack(i, tracks[i], title, artist));
            }
            _suppressTrackAutoPlay = true;
            try
            {
                SelectedTrack = Tracks.FirstOrDefault();
            }
            finally
            {
                _suppressTrackAutoPlay = false;
            }
            Info = $"{tracks.Count} track(s)    {RowItem.FormatSize(e.Size)}";
            if (AutoPlayOnSelect && SelectedTrack is not null)
                Play();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                Info = $"Failed: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoading = false;
        }
    }

    public void RefreshTrackLabels()
    {
        if (Tracks.Count == 0)
            return;
        var labeler = TrackLabeler;
        foreach (var track in Tracks)
        {
            var label = labeler?.Invoke(track.Audio.StreamId);
            track.SongTitle = label?.Title ?? _radioCatalog?.ResolveStreamName(track.Audio.StreamId);
            track.SongArtist = label?.Artist;
        }
    }

    [RelayCommand]
    public void Play()
    {
        if (SelectedTrack is not { } t) return;
        Interlocked.Increment(ref _playGeneration);
        try
        {
            TimeSpan? startAt = PositionSeconds > 0.05 && PositionSeconds < DurationSeconds - 0.05
                ? TimeSpan.FromSeconds(PositionSeconds)
                : null;
            _player.Play(t.Audio, startAt);
            IsPlaying = true;
            _timer.Start();
        }
        catch (Exception ex)
        {
            _status($"Playback failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public void Pause()
    {
        if (!IsPlaying) return;
        Interlocked.Increment(ref _playGeneration);
        PositionSeconds = Math.Clamp(_player.PlaybackPositionSeconds ?? _player.Position.TotalSeconds, 0, Math.Max(0, DurationSeconds));
        _timer.Stop();
        _player.Stop();
        IsPlaying = false;
    }

    public void Stop()
    {
        Interlocked.Increment(ref _playGeneration);
        _timer.Stop();
        _player.Stop();
        IsPlaying = false;
        PositionSeconds = 0;
    }

    [RelayCommand]
    private void StopFromUser()
    {
        bool wasActive = IsPlaying || PositionSeconds > 0.01;
        Stop();
        if (wasActive)
            UserStopped?.Invoke();
    }

    public void SeekTo(double seconds)
    {
        if (SelectedTrack is not { } t || DurationSeconds <= 0) return;
        double clamped = Math.Clamp(seconds, 0, DurationSeconds);
        PositionSeconds = clamped;
        if (IsPlaying)
        {
            try
            {
                _player.Play(t.Audio, TimeSpan.FromSeconds(clamped));
                _timer.Start();
            }
            catch (Exception ex)
            {
                _status($"Seek failed: {ex.Message}");
            }
        }
    }

    public void PreviewScrub(double seconds)
    {
        if (DurationSeconds <= 0) return;
        PositionSeconds = Math.Clamp(seconds, 0, DurationSeconds);
    }

    [RelayCommand]
    public void TogglePlayPause() => TogglePlayStop();

    public void TogglePlayStop()
    {
        if (IsPlaying) Pause();
        else Play();
    }

    private void OnPlaybackFinished(int gen)
    {
        if (gen != Volatile.Read(ref _playGeneration) || _player.IsPlaying)
            return;
        _timer.Stop();
        IsPlaying = false;
        PositionSeconds = 0;
        TrackEnded?.Invoke();
        if (_disposed || !IsOpen || !AutoPlay || Tracks.Count == 0) return;
        int cur = SelectedTrack is null ? -1 : Tracks.IndexOf(SelectedTrack);
        int next = cur + 1;
        if (next >= 0 && next < Tracks.Count)
        {
            _suppressTrackAutoPlay = true;
            try
            {
                SelectedTrack = Tracks[next];
            }
            finally
            {
                _suppressTrackAutoPlay = false;
            }
            Play();
        }
    }

    public bool StepTrack(int delta)
    {
        if (Tracks.Count <= 1) return false;
        int cur = SelectedTrack is null ? 0 : Tracks.IndexOf(SelectedTrack);
        int next = Math.Clamp(cur + delta, 0, Tracks.Count - 1);
        if (next == cur) return true;
        bool shouldPlay = IsPlaying || AutoPlayOnSelect;
        _suppressTrackAutoPlay = true;
        try
        {
            SelectedTrack = Tracks[next];
        }
        finally
        {
            _suppressTrackAutoPlay = false;
        }
        if (shouldPlay)
            Play();
        else
            Stop();
        return true;
    }

    [RelayCommand]
    public void Close()
    {
        _loadCts?.Cancel();
        Stop();
        IsOpen = false;
    }

    public string SuggestedWavName()
    {
        var stem = CurrentRow?.Entry?.Name ?? CurrentRow?.Name ?? "audio";
        if (SelectedTrack is { } t)
            stem = $"{stem}_{t.Index:D2}";
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        return $"{stem}.wav";
    }

    public async Task ExportSelectedWavAsync(string path)
    {
        if (SelectedTrack is not { } t) return;
        try
        {
            await Task.Run(() =>
            {
                using var fs = File.Create(path);
                AwcDecoder.WriteWav(fs, t.Audio);
            });
            _status($"Exported to {path}");
        }
        catch (Exception ex)
        {
            _status($"Export failed: {ex.Message}");
        }
    }

    private void OnFavoritesChanged() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateFavoriteState);

    private void UpdateFavoriteState()
    {
        if (CurrentRow is not { } row) return;
        var key = FavoritesStore.KeyOf(row, _gameRoot());
        if (_favorites.TryGet(key) is { } fav)
        {
            IsFavorite = true;
            FavoriteLabel = fav.Label;
            Title = fav.Label != row.Name ? $"{fav.Label}  [{row.Name}]" : row.Name;
        }
        else if (_favorites.GetLabel(key) is { } lbl)
        {
            IsFavorite = false;
            FavoriteLabel = lbl;
            Title = lbl != row.Name ? $"{lbl}  [{row.Name}]" : row.Name;
        }
        else
        {
            IsFavorite = false;
            FavoriteLabel = string.Empty;
            string catalogName = _radioCatalog is { } catalog && row.Entry is { } entry
                ? catalog.ResolveName(entry.Archive, entry.Offset) ?? string.Empty
                : string.Empty;
            Title = catalogName.Length > 0 && !catalogName.Equals(row.Name, StringComparison.Ordinal)
                ? $"{catalogName}  [{row.Name}]"
                : row.Name;
        }
    }

    private void LoadSavedVolume()
    {
        _loadingVolume = true;
        try
        {
            if (File.Exists(VolumePath))
            {
                var parts = File.ReadAllText(VolumePath).Trim().Split(':');
                if (parts.Length >= 1 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                    VolumePercent = Math.Clamp(v, 0, 100);
                if (parts.Length >= 2 && bool.TryParse(parts[1], out var m))
                    IsMuted = m;
            }
        }
        catch { }
        finally
        {
            _player.Volume = (float)(Math.Clamp(VolumePercent, 0, 100) / 100.0);
            _player.IsMuted = IsMuted;
            _loadingVolume = false;
        }
    }

    private void SaveVolume()
    {
        if (_loadingVolume) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VolumePath)!);
            File.WriteAllText(VolumePath, $"{VolumePercent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}:{IsMuted}");
        }
        catch { }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _favorites.Changed -= OnFavoritesChanged;
        ToolPaths.Changed -= OnToolPathsChanged;
        TagPackOverlayStore.Shared.Changed -= OnTagPacksChanged;
        RadioTranscriptStore.Changed -= OnRadioTranscriptsChanged;
        RadioCatalogStore.Changed -= OnRadioCatalogChanged;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _player.Dispose();
    }
}
