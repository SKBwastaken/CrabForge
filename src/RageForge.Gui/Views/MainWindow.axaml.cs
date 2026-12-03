/* RAGEFORGE - Main Window */

using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using RageForge.Gui.Models;
using RageForge.Gui.ViewModels;

namespace RageForge.Gui.Views;

public partial class MainWindow : Window
{
    private static readonly IBrush ActivePaneBrush = new SolidColorBrush(Color.Parse("#3B82F6"));
    private bool _audioPaneActive;
    private bool _isScrubbingAudio;
    private double _audioPaneWidth = 360;
    private double _modelPaneWidth;
    private bool _lastPreviewWasModel;
    private Point? _lastTextureDrag;
    private double _texZoomScale = 1.0;
    private double _texPanX;
    private double _texPanY;
    private readonly ScaleTransform _texScaleTransform = new(1, 1);
    private readonly TranslateTransform _texTranslateTransform = new(0, 0);

    private readonly System.Collections.Generic.List<int> _findMatchIndices = [];
    private int _findMatchPos = -1;

    public MainWindow()
    {
        InitializeComponent();

        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind == PointerUpdateKind.XButton1Pressed && Vm?.IsExplorerMode == true)
            {
                if (Vm.BackCommand.CanExecute(null))
                    Vm.BackCommand.Execute(null);
                e.Handled = true;
            }
            else if (kind == PointerUpdateKind.XButton2Pressed && Vm?.IsExplorerMode == true)
            {
                if (Vm.ForwardCommand.CanExecute(null))
                    Vm.ForwardCommand.Execute(null);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        MenuOpenFolder.Click += async (_, _) => await PickGameFolderAsync();
        MenuExit.Click += (_, _) => Close();
        MenuOpen.Click += (_, _) => Vm?.Open(Vm.SelectedRow);
        CtxOpen.Click += (_, _) => Vm?.Open(List.SelectedItem as RowItem);
        MenuRevealInArchive.Click += async (_, _) => await RevealSelectedInArchiveAsync();
        CtxRevealInArchive.Click += async (_, _) => await RevealSelectedInArchiveAsync();
        MenuFindInList.Click += (_, _) => OpenFindInListBar();
        FindInListToggleButton.Click += (_, _) => OpenFindInListBar();
        FindInListCloseButton.Click += (_, _) => CloseFindInListBar();
        FindInListNextButton.Click += (_, _) => JumpToFindMatch(1);
        FindInListPrevButton.Click += (_, _) => JumpToFindMatch(-1);
        FindInListBox.TextChanged += (_, _) => UpdateFindMatches(jumpToNearest: true);
        FindInListBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                JumpToFindMatch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseFindInListBar();
                e.Handled = true;
            }
        };
        MenuExtract.Click += async (_, _) => await ExtractAsync();
        CtxExtract.Click += async (_, _) => await ExtractAsync();
        MenuBatchExport.Click += async (_, _) => await BatchExportConvertedAsync();
        CtxBatchExport.Click += async (_, _) => await BatchExportConvertedAsync();
        MenuRename.Click += async (_, _) => await RenameSelectedAsync();
        CtxRename.Click += async (_, _) => await RenameSelectedAsync();
        PopulateColorMenu(MenuColor);
        PopulateColorMenu(CtxColor);
        PopulateColorMenu(AudioCtxColor);
        PopulateColorMenu(RadioCtxColor);
        PopulateColorMenu(ModelCtxColor);
        PopulateColorMenu(TextureCtxColor);
        PopulatePresetsMenus();
        PresetStore.Shared.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(PopulatePresetsMenus);
        PopulateTagVisibilityMenu();
        TagVisibilitySettings.Shared.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(PopulateTagVisibilityMenu);
        TagPackOverlayStore.Shared.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(PopulateTagVisibilityMenu);
        MenuFavorite.Click += async (_, _) => await FavoriteRowAsync(ActiveSelectedRow());
        CtxFavorite.Click += async (_, _) => await FavoriteRowAsync(List.SelectedItem as RowItem);
        MenuUnfavorite.Click += (_, _) => UnfavoriteRow(ActiveSelectedRow());
        CtxUnfavorite.Click += (_, _) => UnfavoriteRow(List.SelectedItem as RowItem);
        TreeCtxNote.Click += async (_, _) => await EditTreeNoteAsync(Tree.SelectedItem as TreeNode);
        TreeCtxClearNote.Click += (_, _) =>
        {
            if (Tree.SelectedItem is TreeNode n) Vm?.SetNodeNote(n, null);
        };
        TreeCtxExportAudio.Click += async (_, _) => await ExportAllAudioFromSelectedArchiveAsync();
        TreeCtxExportTextures.Click += async (_, _) => await ExportAllTexturesFromSelectedArchiveAsync();
        ExplorerExportAudioItem.Click += async (_, _) => await ExportAllAudioFromSelectedArchiveAsync();
        ExplorerExportTexturesItem.Click += async (_, _) => await ExportAllTexturesFromSelectedArchiveAsync();
        Tree.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F2 && Tree.SelectedItem is TreeNode n)
            {
                await EditTreeNoteAsync(n);
                e.Handled = true;
            }
        };
        AudioPreviewTrackList.DoubleTapped += (_, _) => Vm?.AudioPreview.PlayCommand.Execute(null);
        AudioPreviewFavButton.Click += async (_, _) => await FavoriteRowAsync(Vm?.AudioPreview.CurrentRow);
        AudioPreviewExportButton.Click += async (_, _) => await ExportAudioPreviewWavAsync();
        VideoLibraryList.DoubleTapped += (_, _) =>
        {
            if (Vm is { } vm && (VideoLibraryList.SelectedItem as VideoLibraryItem ?? vm.Videos.SelectedItem) is { } vitem)
                vm.Open(vitem.Row);
        };
        VideoLibraryList.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space
                && Vm is { } vm
                && (VideoLibraryList.SelectedItem as VideoLibraryItem ?? vm.Videos.SelectedItem) is { } vitem)
            {
                vm.Open(vitem.Row);
                e.Handled = true;
            }
        };
        VideoPreviewPlayButton.Click += (_, _) =>
        {
            if (Vm?.AudioPreview.CurrentRow is { } r)
                Vm.Open(r);
        };
        VideoTranscriptCopyButton.Click += async (_, _) =>
        {
            if (Vm?.AudioPreview.VideoTranscriptDisplayText is { Length: > 0 } text && Clipboard is { } cb)
            {
                await cb.SetTextAsync(text);
                if (Vm is { } vm) vm.Status = "Copied video transcript to clipboard.";
            }
        };
        VideoTranscriptPopoutButton.Click += (_, _) => OpenVideoTranscriptPopout();
        SetRadVideoButton.Click += async (_, _) => await PickRadVideoAsync();
        AudioWaveform.ScrubPreview += ratio =>
        {
            if (Vm is not { AudioPreview.DurationSeconds: > 0 } vm) return;
            UpdateAudioTimelineByRatio(ratio);
            vm.AudioPreview.PreviewScrub(ratio * vm.AudioPreview.DurationSeconds);
        };
        AudioWaveform.ScrubCommitted += ratio =>
        {
            if (Vm is not { AudioPreview.DurationSeconds: > 0 } vm) return;
            UpdateAudioTimelineByRatio(ratio);
            vm.AudioPreview.SeekTo(ratio * vm.AudioPreview.DurationSeconds);
        };
        AudioTrackHit.SizeChanged += (_, _) => UpdateAudioTimelineVisual();
        AudioTrackHit.PointerPressed += (_, e) =>
        {
            if (Vm is not { AudioPreview.DurationSeconds: > 0 } vm || !e.GetCurrentPoint(AudioTrackHit).Properties.IsLeftButtonPressed) return;
            _isScrubbingAudio = true;
            e.Pointer.Capture(AudioTrackHit);
            ScrubAudioToPointer(e);
            e.Handled = true;
        };
        AudioTrackHit.PointerMoved += (_, e) =>
        {
            if (!_isScrubbingAudio || Vm is not { AudioPreview.DurationSeconds: > 0 }) return;
            ScrubAudioToPointer(e);
            e.Handled = true;
        };
        AudioTrackHit.PointerReleased += (_, e) =>
        {
            if (!_isScrubbingAudio) return;
            _isScrubbingAudio = false;
            if (e.Pointer.Captured == AudioTrackHit)
                e.Pointer.Capture(null);
            if (Vm is { AudioPreview.DurationSeconds: > 0 } vm && AudioTrackHit.Bounds.Width > 1)
            {
                double ratio = Math.Clamp(e.GetPosition(AudioTrackHit).X / AudioTrackHit.Bounds.Width, 0, 1);
                UpdateAudioTimelineByRatio(ratio);
                vm.AudioPreview.SeekTo(ratio * vm.AudioPreview.DurationSeconds);
            }
            e.Handled = true;
        };
        FavOpenButton.Click += (_, _) => Vm?.Open(FavList.SelectedItem as RowItem, Vm.Favorites.Items);
        FavRenameButton.Click += async (_, _) => await FavoriteRowAsync(FavList.SelectedItem as RowItem);
        FavRemoveButton.Click += (_, _) => UnfavoriteRow(FavList.SelectedItem as RowItem);
        FavCtxOpen.Click += (_, _) => Vm?.Open(FavList.SelectedItem as RowItem, Vm.Favorites.Items);
        FavCtxRename.Click += async (_, _) => await FavoriteRowAsync(FavList.SelectedItem as RowItem);
        FavCtxRemove.Click += (_, _) => UnfavoriteRow(FavList.SelectedItem as RowItem);
        FavCtxCopyName.Click += async (_, _) =>
        {
            if (FavList.SelectedItem is RowItem r && Clipboard is not null)
                await Clipboard.SetTextAsync(r.DisplayName);
        };
        FavList.DoubleTapped += (_, _) => Vm?.Open(FavList.SelectedItem as RowItem, Vm.Favorites.Items);
        FavList.KeyDown += async (_, e) =>
        {
            if (Vm is not { } vm || FavList.SelectedItem is not RowItem r) return;
            if (e.Key == Key.Enter) { vm.Open(r, vm.Favorites.Items); e.Handled = true; }
            else if (e.Key == Key.Delete) { UnfavoriteRow(r); e.Handled = true; }
            else if (e.Key == Key.F2) { await FavoriteRowAsync(r); e.Handled = true; }
        };
        TexturesList.DoubleTapped += (_, _) =>
        {
            if (Vm is { } vm && TexturesList.SelectedItem is RowItem r)
                vm.Open(r, vm.Textures.Items);
        };
        TexturesList.SelectionChanged += (_, _) =>
        {
            if (TexturesList.SelectedItem is RowItem r)
                TexturesList.ScrollIntoView(r);
        };
        TextureExportPngButton.Click += async (_, _) => await ExportSelectedTexturePngAsync();
        TextureCtxExportPng.Click += async (_, _) => await ExportSelectedTexturePngAsync();
        TexturePopOutButton.Click += (_, _) =>
        {
            if (Vm is { Textures.SelectedItem: { } r } vm)
                vm.Open(r, vm.Textures.Items);
        };
        TextureCtxOpen.Click += (_, _) =>
        {
            if (Vm is { } vm && TexturesList.SelectedItem is RowItem r)
                vm.Open(r, vm.Textures.Items);
        };
        TextureRevealButton.Click += async (_, _) =>
        {
            if (Vm is { Textures.SelectedItem: { } r } vm)
                await vm.RevealInArchiveAsync(r);
        };
        TextureCtxRevealInArchive.Click += async (_, _) =>
        {
            if (Vm is { } vm && TexturesList.SelectedItem is RowItem r)
                await vm.RevealInArchiveAsync(r);
        };
        TextureCtxCopyName.Click += async (_, _) =>
        {
            if (TexturesList.SelectedItem is RowItem r && Clipboard is not null)
                await Clipboard.SetTextAsync(r.DisplayName);
        };
        TextureCtxCopyHash.Click += async (_, _) =>
        {
            if (TexturesList.SelectedItem is RowItem r && Clipboard is not null)
                await Clipboard.SetTextAsync(r.Texture?.HashHex ?? r.Name);
        };
        TextureCtxFavorite.Click += async (_, _) => await FavoriteRowAsync(TexturesList.SelectedItem as RowItem);
        TextureCtxUnfavorite.Click += (_, _) => UnfavoriteRow(TexturesList.SelectedItem as RowItem);
        TextureCtxRename.Click += async (_, _) => await RenameSelectedAsync();
        TextureFavButton.Click += async (_, _) => await FavoriteRowAsync(Vm?.Textures.SelectedItem);
        TexturesList.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F2 && TexturesList.SelectedItem is RowItem)
            {
                await RenameSelectedAsync();
                e.Handled = true;
            }
        };
        TexturesPreviewSplitter.DragCompleted += (_, _) =>
        {
            if (Vm is { } vm && TexturesMainGrid.ColumnDefinitions.Count >= 5)
            {
                double w = TexturesMainGrid.ColumnDefinitions[4].ActualWidth;
                if (w >= 240)
                    vm.TexturesPreviewPaneWidth = Math.Clamp(Math.Round(w), 240, 900);
            }
        };
        TexturePreviewImage.RenderTransform = new TransformGroup
        {
            Children = { _texScaleTransform, _texTranslateTransform },
        };
        TexturePreviewHost.AddHandler(PointerWheelChangedEvent, OnTexturePreviewWheel, RoutingStrategies.Tunnel);
        TexturePreviewHost.PointerPressed += (_, e) =>
        {
            if (Vm is not { Textures.IsPreviewZoomed: true } || !e.GetCurrentPoint(TexturePreviewHost).Properties.IsLeftButtonPressed) return;
            _lastTextureDrag = e.GetPosition(TexturePreviewHost);
            e.Pointer.Capture(TexturePreviewHost);
        };
        TexturePreviewHost.PointerReleased += (_, e) =>
        {
            _lastTextureDrag = null;
            if (e.Pointer.Captured == TexturePreviewHost)
                e.Pointer.Capture(null);
        };
        TexturePreviewHost.PointerMoved += (_, e) =>
        {
            if (_lastTextureDrag is not { } last || Vm is not { Textures.IsPreviewZoomed: true }) return;
            var p = e.GetPosition(TexturePreviewHost);
            var delta = p - last;
            _texPanX += delta.X;
            _texPanY += delta.Y;
            ClampTexturePreviewPan();
            ApplyTexturePreviewTransform();
            _lastTextureDrag = p;
        };
        TexturePreviewHost.DoubleTapped += (_, _) => Vm?.Textures.ResetPreviewZoom();
        ModelCtxFavorite.Click += async (_, _) => await FavoriteRowAsync(ModelsList.SelectedItem as RowItem);
        ModelCtxUnfavorite.Click += (_, _) => UnfavoriteRow(ModelsList.SelectedItem as RowItem);
        ModelCtxRename.Click += async (_, _) => await RenameSelectedAsync();
        ModelExportAllRelationsButton.Click += async (_, _) => await ExportAllModelRelationsPngAsync();
        PedAutoRotateToggle.IsCheckedChanged += (_, _) => PedViewport.AutoRotate = PedAutoRotateToggle.IsChecked == true;
        PedWireframeToggle.IsCheckedChanged += (_, _) => PedViewport.Wireframe = PedWireframeToggle.IsChecked == true;
        PedTexturesToggle.IsCheckedChanged += (_, _) => PedViewport.ShowTextures = PedTexturesToggle.IsChecked == true;
        PedLockCamToggle.IsCheckedChanged += (_, _) => PedViewport.LockCamera = PedLockCamToggle.IsChecked == true;
        PedFirstPersonToggle.IsCheckedChanged += (_, _) =>
        {
            bool fp = PedFirstPersonToggle.IsChecked == true;
            if (PedViewport.FirstPersonMode != fp)
                PedViewport.FirstPersonMode = fp;
            if (fp) PedViewport.Focus();
        };
        PedViewport.FirstPersonModeChanged += fp =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => PedFirstPersonToggle.IsChecked = fp);
        PedResetCamButton.Click += (_, _) => PedViewport.ResetView(clearSaved: true);
        MenuCopyName.Click += async (_, _) => await CopyAsync(r => r.Name);
        CtxCopyName.Click += async (_, _) => await CopyAsync(r => r.Name);
        MenuCopyPath.Click += async (_, _) => await CopyAsync(r => Vm!.PathOf(r));
        CtxCopyPath.Click += async (_, _) => await CopyAsync(r => Vm!.PathOf(r));
        MenuProperties.Click += (_, _) => Properties();
        CtxProperties.Click += (_, _) => Properties();
        MenuExportTextures.Click += async (_, _) => await ExportTexturesAsync();
        MenuLoadHashNames.Click += async (_, _) => await LoadHashNamesAsync();
        MenuRadVideoSetup.Click += async (_, _) => await new RadVideoSetupDialog().ShowDialog(this);
        MenuToolsTagPacks.Click += (_, _) => OpenPreferencesWindow(PreferencesSection.TagPacks);
        MenuSettingsDirect.Click += (_, _) => OpenPreferencesWindow(PreferencesSection.Appearance);
        MenuClearThumbCache.Click += (_, _) => ClearThumbnailCache();
        PedExportButton.Click += async (_, _) => await ExportPedAsync();
        CtxOpenWorld.Click += (_, _) => Vm?.OpenInWorld(List.SelectedItem as RowItem);
        PlaceList.DoubleTapped += (_, _) => Vm?.World.LoadSelectedCommand.Execute(null);
        WorldViewport.CameraMoved += (eye, height) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Vm?.World.UpdateCamera(eye, height));
        WorldViewport.SceneLost += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => Vm?.World.Reload());
        WorldViewport.StatsUpdated += text => Avalonia.Threading.Dispatcher.UIThread.Post(() => WorldStats.Text = text);

        List.DoubleTapped += (_, _) => Vm?.Open(List.SelectedItem as RowItem);
        List.KeyDown += OnListKeyDown;
        GalleryList.KeyDown += OnListKeyDown;
        GalleryList.SizeChanged += (_, _) => UpdateGalleryColumns();
        GalleryList.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is GalleryRow grow && Vm is { } vm)
            {
                foreach (var item in grow.Items)
                    vm.Thumbnails.RequestThumbnail(item, () => vm.FolderPath);
            }
        };
        var expColumns = new[]
        {
            new WinColumnSpec("#", ResizeNumberHandle, () => Vm?.ShowNumberColumn ?? true, v => { if (Vm is { } vm) vm.ShowNumberColumn = v; },
                () => Vm?.NumberColumnWidth ?? 48, w => { if (Vm is { } vm) vm.NumberColumnWidth = w; }, 32, 160,
                () => FitExplorerColumn("#", r => r.RowNumberText, 32, 160, mono: true)),
            new WinColumnSpec("Name", ResizeNameHandle, null, null,
                () => Vm?.NameColumnWidth ?? 340, w => { if (Vm is { } vm) vm.NameColumnWidth = w; }, 80, 1400,
                () => FitExplorerColumn("Name", r => r.DisplayName, 80, 1400, extraPadding: 54)),
            new WinColumnSpec("Type", ResizeTypeHandle, () => Vm?.ShowTypeColumn ?? true, v => { if (Vm is { } vm) vm.ShowTypeColumn = v; },
                () => Vm?.TypeColumnWidth ?? 140, w => { if (Vm is { } vm) vm.TypeColumnWidth = w; }, 50, 800,
                () => FitExplorerColumn("Type", r => r.Type, 50, 800)),
            new WinColumnSpec("Size", ResizeSizeHandle, () => Vm?.ShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.ShowSizeColumn = v; },
                () => Vm?.SizeColumnWidth ?? 85, w => { if (Vm is { } vm) vm.SizeColumnWidth = w; }, 50, 400,
                () => FitExplorerColumn("Size", r => r.SizeText, 50, 400)),
            new WinColumnSpec("Location", ResizeLocationHandle, () => Vm?.ShowLocationColumn ?? true, v => { if (Vm is { } vm) vm.ShowLocationColumn = v; },
                () => Vm?.LocationColumnWidth ?? 180, w => { if (Vm is { } vm) vm.LocationColumnWidth = w; }, 60, 1200,
                () => FitExplorerColumn("Location", r => r.Location, 60, 1200)),
        };
        AttachWinTableColumns(ExplorerHeaderBar, List, expColumns);

        var radioColumns = new[]
        {
            new WinColumnSpec("#", ResizeRadioNumberHandle, () => Vm?.RadioShowNumberColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowNumberColumn = v; },
                () => Vm?.RadioNumberColumnWidth ?? 40, w => { if (Vm is { } vm) vm.RadioNumberColumnWidth = w; }, 32, 160,
                () => FitRadioColumn("#", t => t.Number.ToString(), 32, 160, mono: true)),
            new WinColumnSpec("Title", ResizeRadioTitleHandle, () => Vm?.RadioShowTitleColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowTitleColumn = v; },
                () => Vm?.RadioTitleColumnWidth ?? 280, w => { if (Vm is { } vm) vm.RadioTitleColumnWidth = w; }, 80, 1400,
                () => FitRadioColumn("Title", t => t.Title, 80, 1400)),
            new WinColumnSpec("Artist", ResizeRadioArtistHandle, () => Vm?.RadioShowArtistColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowArtistColumn = v; },
                () => Vm?.RadioArtistColumnWidth ?? 170, w => { if (Vm is { } vm) vm.RadioArtistColumnWidth = w; }, 60, 1000,
                () => FitRadioColumn("Artist", t => t.ArtistText, 60, 1000)),
            new WinColumnSpec("Kind", ResizeRadioKindHandle, () => Vm?.RadioShowKindColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowKindColumn = v; },
                () => Vm?.RadioKindColumnWidth ?? 68, w => { if (Vm is { } vm) vm.RadioKindColumnWidth = w; }, 50, 400,
                () => FitRadioColumn("Kind", t => t.Kind, 50, 400)),
            new WinColumnSpec("Duration", ResizeRadioDurationHandle, () => Vm?.RadioShowDurationColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowDurationColumn = v; },
                () => Vm?.RadioDurationColumnWidth ?? 70, w => { if (Vm is { } vm) vm.RadioDurationColumnWidth = w; }, 50, 260,
                () => FitRadioColumn("Duration", t => t.DurationText, 50, 260, mono: true)),
            new WinColumnSpec("Size", ResizeRadioSizeHandle, () => Vm?.RadioShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowSizeColumn = v; },
                () => Vm?.RadioSizeColumnWidth ?? 82, w => { if (Vm is { } vm) vm.RadioSizeColumnWidth = w; }, 50, 300,
                () => FitRadioColumn("Size", t => t.SizeText, 50, 300)),
            new WinColumnSpec("Archive", ResizeRadioArchiveHandle, () => Vm?.RadioShowArchiveColumn ?? true, v => { if (Vm is { } vm) vm.RadioShowArchiveColumn = v; },
                () => Vm?.RadioArchiveColumnWidth ?? 155, w => { if (Vm is { } vm) vm.RadioArchiveColumnWidth = w; }, 60, 1000,
                () => FitRadioColumn("Archive", t => t.ArchiveText, 60, 1000)),
        };
        AttachWinTableColumns(RadioStationHeaderBar, RadioStationTrackList, radioColumns);

        var favColumns = new[]
        {
            new WinColumnSpec("Name", ResizeFavoritesNameHandle, () => Vm?.FavoritesShowNameColumn ?? true, v => { if (Vm is { } vm) vm.FavoritesShowNameColumn = v; },
                () => Vm?.FavoritesNameColumnWidth ?? 320, w => { if (Vm is { } vm) vm.FavoritesNameColumnWidth = w; }, 80, 1400,
                () => FitFavoritesColumn("Name", r => r.DisplayName, 80, 1400, extraPadding: 54)),
            new WinColumnSpec("Type", ResizeFavoritesTypeHandle, () => Vm?.FavoritesShowTypeColumn ?? true, v => { if (Vm is { } vm) vm.FavoritesShowTypeColumn = v; },
                () => Vm?.FavoritesTypeColumnWidth ?? 140, w => { if (Vm is { } vm) vm.FavoritesTypeColumnWidth = w; }, 50, 800,
                () => FitFavoritesColumn("Type", r => r.Type, 50, 800)),
            new WinColumnSpec("Size", ResizeFavoritesSizeHandle, () => Vm?.FavoritesShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.FavoritesShowSizeColumn = v; },
                () => Vm?.FavoritesSizeColumnWidth ?? 85, w => { if (Vm is { } vm) vm.FavoritesSizeColumnWidth = w; }, 50, 400,
                () => FitFavoritesColumn("Size", r => r.SizeText, 50, 400)),
            new WinColumnSpec("Location", ResizeFavoritesLocationHandle, () => Vm?.FavoritesShowLocationColumn ?? true, v => { if (Vm is { } vm) vm.FavoritesShowLocationColumn = v; },
                () => Vm?.FavoritesLocationColumnWidth ?? 200, w => { if (Vm is { } vm) vm.FavoritesLocationColumnWidth = w; }, 60, 1200,
                () => FitFavoritesColumn("Location", r => r.Location, 60, 1200)),
        };
        AttachWinTableColumns(FavoritesHeaderBar, FavList, favColumns);

        var modelsColumns = new[]
        {
            new WinColumnSpec("Name", ResizeModelsNameHandle, null, null,
                () => Vm?.ModelsNameColumnWidth ?? 240, w => { if (Vm is { } vm) vm.ModelsNameColumnWidth = w; }, 80, 1400,
                () => FitModelsColumn("Name", r => r.DisplayName, 80, 1400, extraPadding: 54)),
            new WinColumnSpec("Type", ResizeModelsTypeHandle, () => Vm?.ModelsShowTypeColumn ?? true, v => { if (Vm is { } vm) vm.ModelsShowTypeColumn = v; },
                () => Vm?.ModelsTypeColumnWidth ?? 110, w => { if (Vm is { } vm) vm.ModelsTypeColumnWidth = w; }, 50, 800,
                () => FitModelsColumn("Type", r => r.Type, 50, 800)),
            new WinColumnSpec("Size", ResizeModelsSizeHandle, () => Vm?.ModelsShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.ModelsShowSizeColumn = v; },
                () => Vm?.ModelsSizeColumnWidth ?? 82, w => { if (Vm is { } vm) vm.ModelsSizeColumnWidth = w; }, 50, 400,
                () => FitModelsColumn("Size", r => r.SizeText, 50, 400)),
            new WinColumnSpec("Archive", ResizeModelsArchiveHandle, () => Vm?.ModelsShowArchiveColumn ?? true, v => { if (Vm is { } vm) vm.ModelsShowArchiveColumn = v; },
                () => Vm?.ModelsArchiveColumnWidth ?? 155, w => { if (Vm is { } vm) vm.ModelsArchiveColumnWidth = w; }, 60, 1000,
                () => FitModelsColumn("Archive", r => r.Location, 60, 1000)),
        };
        AttachWinTableColumns(ModelsHeaderBar, ModelsList, modelsColumns);

        var texturesColumns = new[]
        {
            new WinColumnSpec("Name", ResizeTexturesNameHandle, null, null,
                () => Vm?.TexturesNameColumnWidth ?? 230, w => { if (Vm is { } vm) vm.TexturesNameColumnWidth = w; }, 80, 1400,
                () => FitTexturesColumn("Name", r => r.DisplayName, 80, 1400, extraPadding: 54)),
            new WinColumnSpec("Format / Size", ResizeTexturesFormatHandle, () => Vm?.TexturesShowFormatColumn ?? true, v => { if (Vm is { } vm) vm.TexturesShowFormatColumn = v; },
                () => Vm?.TexturesFormatColumnWidth ?? 175, w => { if (Vm is { } vm) vm.TexturesFormatColumnWidth = w; }, 70, 800,
                () => FitTexturesColumn("Format / Size", r => r.Type, 70, 800, mono: true)),
            new WinColumnSpec("Bytes", ResizeTexturesSizeHandle, () => Vm?.TexturesShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.TexturesShowSizeColumn = v; },
                () => Vm?.TexturesSizeColumnWidth ?? 82, w => { if (Vm is { } vm) vm.TexturesSizeColumnWidth = w; }, 50, 400,
                () => FitTexturesColumn("Bytes", r => r.SizeText, 50, 400)),
            new WinColumnSpec("Store / Archive", ResizeTexturesLocationHandle, () => Vm?.TexturesShowLocationColumn ?? true, v => { if (Vm is { } vm) vm.TexturesShowLocationColumn = v; },
                () => Vm?.TexturesLocationColumnWidth ?? 155, w => { if (Vm is { } vm) vm.TexturesLocationColumnWidth = w; }, 60, 1000,
                () => FitTexturesColumn("Store / Archive", r => r.Location, 60, 1000)),
        };
        AttachWinTableColumns(TexturesHeaderBar, TexturesList, texturesColumns);

        var audioColumns = new[]
        {
            new WinColumnSpec("Name", ResizeAudioNameHandle, null, null,
                () => Vm?.AudioNameColumnWidth ?? 260, w => { if (Vm is { } vm) vm.AudioNameColumnWidth = w; }, 80, 1400,
                () => FitAudioColumn("Name", r => r.DisplayName, 80, 1400, extraPadding: 54)),
            new WinColumnSpec("Group", ResizeAudioGroupHandle, () => Vm?.AudioShowGroupColumn ?? true, v => { if (Vm is { } vm) vm.AudioShowGroupColumn = v; },
                () => Vm?.AudioGroupColumnWidth ?? 145, w => { if (Vm is { } vm) vm.AudioGroupColumnWidth = w; }, 60, 600,
                () => FitAudioColumn("Group", r => r.GroupLabel, 60, 600)),
            new WinColumnSpec("Tracks", ResizeAudioTracksHandle, () => Vm?.AudioShowTracksColumn ?? true, v => { if (Vm is { } vm) vm.AudioShowTracksColumn = v; },
                () => Vm?.AudioTracksColumnWidth ?? 56, w => { if (Vm is { } vm) vm.AudioTracksColumnWidth = w; }, 44, 200,
                () => FitAudioColumn("Tracks", r => r.TracksText, 44, 200, mono: true)),
            new WinColumnSpec("Length", ResizeAudioLengthHandle, () => Vm?.AudioShowLengthColumn ?? true, v => { if (Vm is { } vm) vm.AudioShowLengthColumn = v; },
                () => Vm?.AudioLengthColumnWidth ?? 64, w => { if (Vm is { } vm) vm.AudioLengthColumnWidth = w; }, 50, 220,
                () => FitAudioColumn("Length", r => r.DurationText, 50, 220, mono: true)),
            new WinColumnSpec("Format", ResizeAudioFormatHandle, () => Vm?.AudioShowFormatColumn ?? true, v => { if (Vm is { } vm) vm.AudioShowFormatColumn = v; },
                () => Vm?.AudioFormatColumnWidth ?? 135, w => { if (Vm is { } vm) vm.AudioFormatColumnWidth = w; }, 60, 600,
                () => FitAudioColumn("Format", r => r.FormatText, 60, 600, mono: true)),
            new WinColumnSpec("Size", ResizeAudioSizeHandle, () => Vm?.AudioShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.AudioShowSizeColumn = v; },
                () => Vm?.AudioSizeColumnWidth ?? 82, w => { if (Vm is { } vm) vm.AudioSizeColumnWidth = w; }, 50, 300,
                () => FitAudioColumn("Size", r => r.SizeText, 50, 300)),
            new WinColumnSpec("Archive", ResizeAudioArchiveHandle, () => Vm?.AudioShowArchiveColumn ?? true, v => { if (Vm is { } vm) vm.AudioShowArchiveColumn = v; },
                () => Vm?.AudioArchiveColumnWidth ?? 160, w => { if (Vm is { } vm) vm.AudioArchiveColumnWidth = w; }, 60, 1000,
                () => FitAudioColumn("Archive", r => r.ArchiveText, 60, 1000)),
        };
        AttachWinTableColumns(AudioHeaderBar, AudioLibraryList, audioColumns);

        var radioBankColumns = new[]
        {
            new WinColumnSpec("Name", ResizeRadioBankNameHandle, null, null,
                () => Vm?.RadioBankNameColumnWidth ?? 260, w => { if (Vm is { } vm) vm.RadioBankNameColumnWidth = w; }, 80, 1400,
                () => FitRadioBankColumn("Name", r => r.DisplayName, 80, 1400, extraPadding: 54)),
            new WinColumnSpec("Type", ResizeRadioBankTypeHandle, () => Vm?.RadioBankShowTypeColumn ?? true, v => { if (Vm is { } vm) vm.RadioBankShowTypeColumn = v; },
                () => Vm?.RadioBankTypeColumnWidth ?? 115, w => { if (Vm is { } vm) vm.RadioBankTypeColumnWidth = w; }, 55, 500,
                () => FitRadioBankColumn("Type", r => r.TypeText, 55, 500)),
            new WinColumnSpec("Tracks", ResizeRadioBankTracksHandle, () => Vm?.RadioBankShowTracksColumn ?? true, v => { if (Vm is { } vm) vm.RadioBankShowTracksColumn = v; },
                () => Vm?.RadioBankTracksColumnWidth ?? 58, w => { if (Vm is { } vm) vm.RadioBankTracksColumnWidth = w; }, 44, 200,
                () => FitRadioBankColumn("Tracks", r => r.TracksText, 44, 200, mono: true)),
            new WinColumnSpec("Length", ResizeRadioBankLengthHandle, () => Vm?.RadioBankShowLengthColumn ?? true, v => { if (Vm is { } vm) vm.RadioBankShowLengthColumn = v; },
                () => Vm?.RadioBankLengthColumnWidth ?? 64, w => { if (Vm is { } vm) vm.RadioBankLengthColumnWidth = w; }, 50, 220,
                () => FitRadioBankColumn("Length", r => r.DurationText, 50, 220, mono: true)),
            new WinColumnSpec("Size", ResizeRadioBankSizeHandle, () => Vm?.RadioBankShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.RadioBankShowSizeColumn = v; },
                () => Vm?.RadioBankSizeColumnWidth ?? 82, w => { if (Vm is { } vm) vm.RadioBankSizeColumnWidth = w; }, 50, 300,
                () => FitRadioBankColumn("Size", r => r.SizeText, 50, 300)),
            new WinColumnSpec("Archive", ResizeRadioBankArchiveHandle, () => Vm?.RadioBankShowArchiveColumn ?? true, v => { if (Vm is { } vm) vm.RadioBankShowArchiveColumn = v; },
                () => Vm?.RadioBankArchiveColumnWidth ?? 155, w => { if (Vm is { } vm) vm.RadioBankArchiveColumnWidth = w; }, 60, 1000,
                () => FitRadioBankColumn("Archive", r => r.ArchiveText, 60, 1000)),
        };
        AttachWinTableColumns(RadioBankHeaderBar, RadioBankList, radioBankColumns);

        var radioSongColumns = new[]
        {
            new WinColumnSpec("Song", ResizeRadioSongNameHandle, null, null,
                () => Vm?.RadioSongNameColumnWidth ?? 260, w => { if (Vm is { } vm) vm.RadioSongNameColumnWidth = w; }, 80, 1400,
                () => FitRadioSongColumn("Song", r => r.DisplayName, 80, 1400, extraPadding: 34)),
            new WinColumnSpec("Artist", ResizeRadioSongArtistHandle, () => Vm?.RadioSongShowArtistColumn ?? true, v => { if (Vm is { } vm) vm.RadioSongShowArtistColumn = v; },
                () => Vm?.RadioSongArtistColumnWidth ?? 170, w => { if (Vm is { } vm) vm.RadioSongArtistColumnWidth = w; }, 60, 1000,
                () => FitRadioSongColumn("Artist", r => r.ArtistText, 60, 1000)),
            new WinColumnSpec("Duration", ResizeRadioSongDurationHandle, () => Vm?.RadioSongShowDurationColumn ?? true, v => { if (Vm is { } vm) vm.RadioSongShowDurationColumn = v; },
                () => Vm?.RadioSongDurationColumnWidth ?? 70, w => { if (Vm is { } vm) vm.RadioSongDurationColumnWidth = w; }, 50, 260,
                () => FitRadioSongColumn("Duration", r => r.DurationText, 50, 260, mono: true)),
            new WinColumnSpec("Size", ResizeRadioSongSizeHandle, () => Vm?.RadioSongShowSizeColumn ?? true, v => { if (Vm is { } vm) vm.RadioSongShowSizeColumn = v; },
                () => Vm?.RadioSongSizeColumnWidth ?? 82, w => { if (Vm is { } vm) vm.RadioSongSizeColumnWidth = w; }, 50, 300,
                () => FitRadioSongColumn("Size", r => r.SizeText, 50, 300)),
            new WinColumnSpec("Archive", ResizeRadioSongArchiveHandle, () => Vm?.RadioSongShowArchiveColumn ?? true, v => { if (Vm is { } vm) vm.RadioSongShowArchiveColumn = v; },
                () => Vm?.RadioSongArchiveColumnWidth ?? 155, w => { if (Vm is { } vm) vm.RadioSongArchiveColumnWidth = w; }, 60, 1000,
                () => FitRadioSongColumn("Archive", r => r.ArchiveText, 60, 1000)),
        };
        AttachWinTableColumns(RadioSongHeaderBar, RadioSongList, radioSongColumns);
        List.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        List.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        GalleryList.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        GalleryList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        AudioPreviewPane.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(true, focusControl: false), RoutingStrategies.Tunnel);
        AudioPreviewTrackList.GotFocus += (_, _) => SetAudioPaneActive(true, focusControl: false);
        AudioLibraryList.DoubleTapped += (_, _) =>
        {
            if (AudioLibraryList.SelectedItem is AudioRowItem ai)
                Vm?.Open(ai.Row);
        };
        AudioLibraryList.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && AudioLibraryList.SelectedItem is AudioRowItem ai)
            {
                Vm?.Open(ai.Row);
                e.Handled = true;
            }
            else if (e.Key == Key.F2)
            {
                await RenameSelectedAsync();
                e.Handled = true;
            }
        };
        AudioLibraryList.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        AudioLibraryList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        AudioCtxOpen.Click += (_, _) =>
        {
            if (AudioLibraryList.SelectedItem is AudioRowItem ai)
                Vm?.Open(ai.Row);
        };
        AudioCtxRevealInArchive.Click += async (_, _) => await RevealSelectedInArchiveAsync();
        AudioCtxExportWav.Click += async (_, _) => await ExportAudioPreviewWavAsync();
        AudioCtxExportArchive.Click += async (_, _) => await ExportAllAudioFromSelectedArchiveAsync();
        AudioExportArchiveButton.Click += async (_, _) => await ExportAllAudioFromSelectedArchiveAsync();
        ModelPreviewFavButton.Click += (_, _) => Vm?.ModelPreview.ToggleFavorite();
        ModelPreviewOpenButton.Click += (_, _) =>
        {
            if (Vm?.ModelPreview.CurrentRow is { } row)
                Vm.Open(row);
        };
        ModelPreviewExportButton.Click += async (_, _) =>
        {
            if (Vm is not { ModelPreview.CurrentRow: { } row } vm) return;
            if (await PickOutputFolderAsync("Export model .glb to folder") is { } dir)
                await vm.BatchExportConvertedAsync([row], dir);
        };
        ModelPreviewAutoRotate.IsCheckedChanged += (_, _) =>
            ModelPreviewViewport.AutoRotate = ModelPreviewAutoRotate.IsChecked == true;
        ModelPreviewWireframe.IsCheckedChanged += (_, _) =>
            ModelPreviewViewport.Wireframe = ModelPreviewWireframe.IsChecked == true;
        ModelPreviewTextures.IsCheckedChanged += (_, _) =>
            ModelPreviewViewport.ShowTextures = ModelPreviewTextures.IsChecked == true;
        ModelPreviewLockCamera.IsCheckedChanged += (_, _) =>
            ModelPreviewViewport.LockCamera = ModelPreviewLockCamera.IsChecked == true;
        ModelPreviewResetButton.Click += (_, _) => ModelPreviewViewport.ResetView(clearSaved: true);
        WorldFirstPersonToggle.IsCheckedChanged += (_, _) =>
        {
            bool fp = WorldFirstPersonToggle.IsChecked == true;
            WorldViewport.FirstPersonMode = fp;
            if (fp) WorldViewport.Focus();
        };
        WorldViewport.FirstPersonModeChanged += fp =>
        {
            if (WorldFirstPersonToggle.IsChecked != fp)
                WorldFirstPersonToggle.IsChecked = fp;
            WorldControlsHint.Text = fp
                ? "FPS Mode · Click viewport for mouse look · WASD: move · Space: up · Ctrl: down · Shift: faster · Wheel: speed · Esc: release mouse · F: Orbit"
                : "Left drag: look · Right drag: pan · Wheel: zoom · WASD: move · E/Space: up · C: down · Shift: faster · F: First Person";
        };
        AudioCtxRename.Click += async (_, _) => await RenameSelectedAsync();
        AudioCtxFavorite.Click += async (_, _) => await FavoriteRowAsync(ActiveSelectedRow());
        AudioCtxUnfavorite.Click += (_, _) => UnfavoriteRow(ActiveSelectedRow());
        AudioCtxCopyName.Click += async (_, _) =>
        {
            var names = AudioLibraryList.SelectedItems?.OfType<AudioRowItem>().Select(a => a.DisplayName).ToList() ?? [];
            if (names.Count > 0 && Clipboard is not null)
                await Clipboard.SetTextAsync(string.Join(Environment.NewLine, names));
        };
        AudioSearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || Vm is not { AudioLibrary.Items.Count: > 0 } vm) return;
            vm.AudioLibrary.SelectedItem ??= vm.AudioLibrary.Items[0];
            SetAudioPaneActive(false, focusControl: true);
            e.Handled = true;
        };
        ModelsList.DoubleTapped += (_, _) =>
        {
            if (ModelsList.SelectedItem is RowItem row)
                Vm?.Open(row);
        };
        ModelsList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && ModelsList.SelectedItem is RowItem row)
            {
                Vm?.Open(row);
                e.Handled = true;
            }
        };
        ModelCtxOpen.Click += (_, _) =>
        {
            if (ModelsList.SelectedItem is RowItem row)
                Vm?.Open(row);
        };
        ModelCtxRevealInArchive.Click += async (_, _) => await RevealSelectedInArchiveAsync();
        ModelCtxExportGlb.Click += async (_, _) =>
        {
            if (Vm is not { } vm) return;
            var rows = ModelsList.SelectedItems?.OfType<RowItem>().ToList() ?? [];
            if (rows.Count == 0 && ModelsList.SelectedItem is RowItem single)
                rows.Add(single);
            if (rows.Count == 0) return;
            if (await PickOutputFolderAsync("Export model .glb to folder") is { } dir)
                await vm.BatchExportConvertedAsync(rows, dir);
        };
        ModelCtxCopyName.Click += async (_, _) =>
        {
            if (ModelsList.SelectedItem is RowItem row && Clipboard is not null)
                await Clipboard.SetTextAsync(row.DisplayName);
        };
        ModelSearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || Vm is not { Models.Items.Count: > 0 } vm) return;
            vm.Models.SelectedItem ??= vm.Models.Items[0];
            ModelsList.SelectedItem = vm.Models.SelectedItem;
            ModelsList.Focus();
            if (vm.Models.SelectedItem is { } row)
                ModelsList.ScrollIntoView(row);
            e.Handled = true;
        };
        RadioBankList.DoubleTapped += (_, _) =>
        {
            if (RadioBankList.SelectedItem is RadioBankItem bank)
                Vm?.Open(bank.Row);
        };
        RadioBankList.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F2)
            {
                await RenameSelectedAsync();
                e.Handled = true;
            }
        };
        RadioBankList.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        RadioBankList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        RadioGroupList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            SetAudioPaneActive(false, focusControl: false);
            if (e.Source is Visual v && v.DataContext is RadioBankGroupNode group
                && !group.IsHostCandidatesView
                && Vm?.Radio.SelectedStation is not null)
                Vm.Radio.ClearStationFilterCommand.Execute(null);
        }, RoutingStrategies.Tunnel);
        RadioGroupList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        RadioStationList.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        RadioStationList.Tapped += (_, _) =>
        {
            if (Vm?.Radio is { SelectedStation: not null, IsStationPlaylistMode: false } radio)
                radio.ShowStationPlaylistCommand.Execute(null);
        };
        RadioStationList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        RadioCtxOpen.Click += (_, _) =>
        {
            if (RadioBankList.SelectedItem is RadioBankItem bank)
                Vm?.Open(bank.Row);
        };
        RadioCtxRevealInArchive.Click += async (_, _) => await RevealSelectedInArchiveAsync();
        RadioCtxExportStation.Click += async (_, _) => await ExportRadioStationWavsAsync();
        RadioCtxRename.Click += async (_, _) => await RenameSelectedAsync();
        RadioCtxLabelHost.Click += (_, _) => Vm?.Radio.LabelSelectedBankAsHostCommand.Execute(null);
        RadioCtxFavorite.Click += async (_, _) => await FavoriteRowAsync(ActiveSelectedRow());
        RadioCtxUnfavorite.Click += (_, _) => UnfavoriteRow(ActiveSelectedRow());
        RadioCtxCopyName.Click += async (_, _) =>
        {
            var names = RadioBankList.SelectedItems?.OfType<RadioBankItem>().Select(a => a.DisplayName).ToList() ?? [];
            if (names.Count == 0 && Vm?.Radio.SelectedBank is { } selected)
                names.Add(selected.DisplayName);
            if (names.Count > 0 && Clipboard is not null)
                await Clipboard.SetTextAsync(string.Join(Environment.NewLine, names));
        };
        RadioExportStationButton.Click += async (_, _) => await ExportRadioStationWavsAsync();
        RadioImportCatalogButton.Click += async (_, _) => await ImportRadioCatalogAsync();
        RadioExportCatalogButton.Click += async (_, _) => await ExportRadioCatalogAsync();
        RadioSimDebugScrollBottomButton.Click += (_, _) => ScrollRadioDebugLogToBottom();
        RadioSimDebugLogBox.TextChanged += (_, _) => ScrollRadioDebugLogToBottom();
        RadioStationList.DoubleTapped += (_, _) =>
        {
            if (Vm is { } vm && vm.Radio.CanRenameSelectedBank)
                vm.Radio.RenameSelectedBankToStationCommand.Execute(null);
        };
        RadioSongList.DoubleTapped += (_, _) => Vm?.AudioPreview.PlayCommand.Execute(null);
        RadioSongList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Vm?.AudioPreview.PlayCommand.Execute(null);
                e.Handled = true;
            }
        };
        RadioSongList.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        RadioSongList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        RadioStationTrackList.DoubleTapped += (_, _) => Vm?.AudioPreview.PlayCommand.Execute(null);
        RadioStationTrackList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Vm?.AudioPreview.PlayCommand.Execute(null);
                e.Handled = true;
            }
        };
        RadioStationTrackList.AddHandler(PointerPressedEvent, (_, _) => SetAudioPaneActive(false, focusControl: false), RoutingStrategies.Tunnel);
        RadioStationTrackList.GotFocus += (_, _) => SetAudioPaneActive(false, focusControl: false);
        RadioSongCtxPlay.Click += (_, _) => Vm?.AudioPreview.PlayCommand.Execute(null);
        RadioSongCtxExportWav.Click += async (_, _) => await ExportAudioPreviewWavAsync();
        RadioSongCtxCopyName.Click += async (_, _) =>
        {
            if (Vm?.Radio.SelectedSong is { } song && Clipboard is not null)
                await Clipboard.SetTextAsync(song.DisplayName);
        };
        RadioSongSearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || Vm is not { Radio.Songs.Count: > 0 } vm) return;
            vm.Radio.SelectedSong ??= vm.Radio.Songs[0];
            RadioSongList.SelectedItem ??= vm.Radio.SelectedSong;
            RadioSongList.Focus();
            if (vm.Radio.SelectedSong is { } song)
                RadioSongList.ScrollIntoView(song);
            e.Handled = true;
        };
        RadioBankSearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || Vm is not { Radio.Banks.Count: > 0 } vm) return;
            vm.Radio.SelectedBank ??= vm.Radio.Banks[0];
            SetAudioPaneActive(false, focusControl: true);
            e.Handled = true;
        };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || Vm is not { Rows.Count: > 0 } vm) return;
            vm.SelectedRow ??= vm.Rows[0];
            SetAudioPaneActive(false, focusControl: true);
            e.Handled = true;
        };
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.AudioPreview.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AudioPreviewViewModel.SelectedTrack) && vm.AudioPreview.SelectedTrack is { } tr)
                    AudioPreviewTrackList.ScrollIntoView(tr);
                if (e.PropertyName is nameof(AudioPreviewViewModel.PositionSeconds) or nameof(AudioPreviewViewModel.DurationSeconds) && !_isScrubbingAudio)
                    UpdateAudioTimelineVisual();
                if (e.PropertyName == nameof(AudioPreviewViewModel.IsVideoMode))
                {
                    if (vm.AudioPreview.IsVideoMode)
                        SetAudioPaneActive(false, focusControl: false);
                    else
                        UpdatePaneFocusVisuals();
                    return;
                }
                if (e.PropertyName != nameof(AudioPreviewViewModel.IsOpen)) return;
                UpdateAudioPaneColumnWidth(vm.ShowPreviewPane);
                if (!vm.ShowAudioPreviewPane)
                    SetAudioPaneActive(false, focusControl: false);
                else
                    UpdatePaneFocusVisuals();
            };
            vm.ViewerRequested += ShowViewer;
            vm.FirstLaunchPromptRequested += () => Avalonia.Threading.Dispatcher.UIThread.Post(async () => await ShowFirstLaunchPromptAsync());
            vm.IndexScanPromptRequested += count => Avalonia.Threading.Dispatcher.UIThread.Post(async () => await ShowIndexScanPromptAsync(count));
            vm.World.ChunkReady += (chunk, scene) => WorldViewport.AddChunk(chunk, scene, chunk.Level);
            vm.World.ChunkDropped += cell => WorldViewport.RemoveChunk(cell);
            vm.World.UploadBacklog = () => WorldViewport.UploadBacklog;
            vm.World.NativeFormats = WorldViewport.IsNative;
            WorldViewport.TextureSource = vm.World.TextureMips;
            WorldViewport.UploadsDrained += () => Avalonia.Threading.Dispatcher.UIThread.Post(vm.World.ResumeStreaming);
            vm.World.StreamStarted += (target, radius, camera) => WorldViewport.BeginStreaming(target, radius, camera);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(MainViewModel.GalleryTileSize) or nameof(MainViewModel.IsGalleryView))
                    UpdateGalleryColumns();
                else if (e.PropertyName == nameof(MainViewModel.Rows))
                {
                    if (FindInListBar.IsVisible)
                        UpdateFindMatches(jumpToNearest: false);
                }
                else if (e.PropertyName is nameof(MainViewModel.IsWorldMode)
                    or nameof(MainViewModel.IsPedsMode)
                    or nameof(MainViewModel.IsModelsMode)
                    or nameof(MainViewModel.IsTexturesMode)
                    or nameof(MainViewModel.IsAudioMode)
                    or nameof(MainViewModel.IsRadioMode)
                    or nameof(MainViewModel.IsFavoritesMode)
                    or nameof(MainViewModel.IsExplorerMode))
                {
                    if (!vm.IsWorldMode && WorldViewport.FirstPersonMode) WorldViewport.FirstPersonMode = false;
                    if (!vm.IsPedsMode && PedViewport.FirstPersonMode) PedViewport.FirstPersonMode = false;
                    if (!vm.ShowModelPreviewPane && ModelPreviewViewport.FirstPersonMode) ModelPreviewViewport.FirstPersonMode = false;
                }
                else if (e.PropertyName is nameof(MainViewModel.ShowPreviewPane)
                    or nameof(MainViewModel.ShowAudioPreviewPane)
                    or nameof(MainViewModel.ShowModelPreviewPane))
                {
                    UpdateAudioPaneColumnWidth(vm.ShowPreviewPane);
                    if (!vm.ShowAudioPreviewPane)
                        SetAudioPaneActive(false, focusControl: false);
                    else
                        UpdatePaneFocusVisuals();
                }
            };
            UpdateGalleryColumns();
            if (TexturesMainGrid.ColumnDefinitions.Count >= 5)
                TexturesMainGrid.ColumnDefinitions[4].Width = new GridLength(vm.TexturesPreviewPaneWidth, GridUnitType.Pixel);
            vm.Textures.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(TexturesViewModel.PreviewImage) or nameof(TexturesViewModel.PreviewZoom))
                    UpdateTexturePreviewZoomedSize();
            };
        };
        Opened += async (_, _) =>
        {
            var current = RageForge.Gui.Update.Updater.CurrentVersion;
            if (ChangelogStore.ShouldShowAfterUpdate(current))
            {
                ChangelogStore.MarkSeen(current);
                await new ChangelogDialog().ShowDialog(this);
            }

            if (Environment.GetCommandLineArgs().Contains("--test-bink-prompt", StringComparer.OrdinalIgnoreCase))
                await IndexPromptDialog.ForFirstLaunch(simulateMissingBink: true).ShowDialog<IndexPromptChoice?>(this);
        };
        Closed += (_, _) => Vm?.Dispose();
    }

    private void UpdateGalleryColumns()
    {
        if (Vm is not { } vm || GalleryList.Bounds.Width <= 0) return;
        vm.GalleryColumns = Math.Max(1, (int)((GalleryList.Bounds.Width - 20) / (vm.GalleryTileSize + 10)));
    }

    private void OnGalleryCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: RowItem item } && Vm is { } vm)
            vm.SelectedRow = item;
    }

    private void OnGalleryCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: RowItem item } && Vm is { } vm)
        {
            vm.Open(item);
            e.Handled = true;
        }
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Enter:
                vm.Open(vm.SelectedRow);
                e.Handled = true;
                break;
            case Key.Back:
                vm.BackCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.F2:
                _ = RenameSelectedAsync();
                e.Handled = true;
                break;
        }
    }

    private RageForge.Gui.Controls.ModelViewport? ActiveFirstPersonViewport()
    {
        if (Vm is not { } vm) return null;
        if (vm.IsWorldMode) return WorldViewport;
        if (vm.IsPedsMode) return PedViewport;
        if (vm.ShowModelPreviewPane) return ModelPreviewViewport;
        return null;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox && ActiveFirstPersonViewport() is { } fpViewport)
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None)
            {
                fpViewport.FirstPersonMode = !fpViewport.FirstPersonMode;
                if (fpViewport.FirstPersonMode)
                    fpViewport.Focus();
                e.Handled = true;
                return;
            }
            if (fpViewport.FirstPersonMode)
            {
                if (e.Key == Key.Escape)
                {
                    fpViewport.FirstPersonMode = false;
                    e.Handled = true;
                }
                return;
            }
        }
        if (e.Source is not TextBox && Vm is { } presetVm && (presetVm.IsExplorerMode || presetVm.IsModelsMode || presetVm.IsTexturesMode || presetVm.IsAudioMode || presetVm.IsRadioMode || presetVm.IsFavoritesMode)
            && PresetStore.Shared.FindByKey(e) is { } matchedPreset)
        {
            ApplyPresetToSelected(matchedPreset);
            e.Handled = true;
            return;
        }
        if (Vm is { } mode && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.D5 or Key.D6 or Key.D7)
        {
            if (e.Key == Key.D1) mode.IsExplorerMode = true;
            else if (e.Key == Key.D2) mode.IsModelsSection = true;
            else if (e.Key == Key.D3) mode.IsTexturesMode = true;
            else if (e.Key == Key.D4) mode.IsVideoMode = true;
            else if (e.Key == Key.D5) mode.IsAudioMode = true;
            else if (e.Key == Key.D6) mode.IsRadioMode = true;
            else mode.IsFavoritesMode = true;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (Vm?.IsFavoritesMode == true)
            {
                FavSearchBox.Focus();
                FavSearchBox.SelectAll();
            }
            else if (Vm?.IsTexturesMode == true)
            {
                TextureSearchBox.Focus();
                TextureSearchBox.SelectAll();
            }
            else if (Vm?.IsAudioMode == true)
            {
                AudioSearchBox.Focus();
                AudioSearchBox.SelectAll();
            }
            else if (Vm?.IsModelsMode == true)
            {
                ModelSearchBox.Focus();
                ModelSearchBox.SelectAll();
            }
            else if (Vm?.IsRadioMode == true)
            {
                if (Vm.Radio.IsSongsMode)
                {
                    RadioSongSearchBox.Focus();
                    RadioSongSearchBox.SelectAll();
                }
                else if (Vm.Radio.IsStationPlaylistMode)
                {
                    RadioStationTrackList.Focus();
                }
                else
                {
                    RadioBankSearchBox.Focus();
                    RadioBankSearchBox.SelectAll();
                }
            }
            else
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.G && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Vm?.IsExplorerMode == true)
        {
            OpenFindInListBar();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F3 && Vm?.IsExplorerMode == true && !string.IsNullOrWhiteSpace(FindInListBox.Text))
        {
            if (!FindInListBar.IsVisible)
                OpenFindInListBar();
            JumpToFindMatch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (e.Source is not TextBox && e.Key == Key.R && e.KeyModifiers == KeyModifiers.None
            && Vm is { } renameVm && (renameVm.IsExplorerMode || renameVm.IsModelsMode || renameVm.IsTexturesMode || renameVm.IsAudioMode || renameVm.IsRadioMode || renameVm.IsFavoritesMode))
        {
            if (renameVm.IsExplorerMode && IsInside(e.Source, Tree) && Tree.SelectedItem is TreeNode treeNode)
                _ = EditTreeNoteAsync(treeNode);
            else
                _ = RenameSelectedAsync();
            e.Handled = true;
            return;
        }

        if (e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None
            && e.Key == KeybindingsStore.Shared.RandomAsset && Vm is not null)
        {
            if (SelectRandomActiveItem())
            {
                e.Handled = true;
                return;
            }
        }

        if (Vm is { IsPedsMode: true } pedVm && e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None && pedVm.Peds.Peds.Count > 0)
        {
            var kb = KeybindingsStore.Shared;
            int delta = e.Key == kb.PrevFile || e.Key == kb.PrevSubItem ? -1
                : e.Key == kb.NextFile || e.Key == kb.NextSubItem ? 1 : 0;
            if (delta != 0)
            {
                int cur = PedList.SelectedIndex;
                int next = cur < 0 ? 0 : Math.Clamp(cur + delta, 0, pedVm.Peds.Peds.Count - 1);
                PedList.SelectedIndex = next;
                PedList.ScrollIntoView(pedVm.Peds.Peds[next]);
                e.Handled = true;
                return;
            }
        }

        if (Vm is { IsModelsMode: true } modelsVm && e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None && modelsVm.Models.Items.Count > 0)
        {
            var kb = KeybindingsStore.Shared;
            bool inGroups = IsInside(e.Source, ModelGroupList);
            int delta = e.Key == kb.PrevFile || (!inGroups && e.Key == Key.Up) ? -1
                : e.Key == kb.NextFile || (!inGroups && e.Key == Key.Down) ? 1 : 0;
            if (delta != 0)
            {
                int cur = ModelsList.SelectedIndex;
                int next = cur < 0 ? 0 : Math.Clamp(cur + delta, 0, modelsVm.Models.Items.Count - 1);
                ModelsList.SelectedIndex = next;
                ModelsList.ScrollIntoView(modelsVm.Models.Items[next]);
                e.Handled = true;
                return;
            }
        }

        if (Vm is { IsTexturesMode: true } texVm && e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None)
        {
            var kb = KeybindingsStore.Shared;
            if (texVm.Textures.HasDictionary && texVm.Textures.DictTextures.Count > 1
                && (e.Key == kb.PrevSubItem || e.Key == kb.NextSubItem))
            {
                int curSub = texVm.Textures.SelectedDictTexture is { } curDt
                    ? texVm.Textures.DictTextures.IndexOf(curDt)
                    : 0;
                int nextSub = Math.Clamp(curSub + (e.Key == kb.PrevSubItem ? -1 : 1), 0, texVm.Textures.DictTextures.Count - 1);
                texVm.Textures.SelectedDictTexture = texVm.Textures.DictTextures[nextSub];
                e.Handled = true;
                return;
            }
            if (texVm.Textures.Items.Count > 0)
            {
                bool inSidebar = IsInside(e.Source, TextureGroupList) || IsInside(e.Source, TextureStoreList);
                int delta = e.Key == kb.PrevFile || (!inSidebar && e.Key == Key.Up) ? -1
                    : e.Key == kb.NextFile || (!inSidebar && e.Key == Key.Down) ? 1 : 0;
                if (delta != 0)
                {
                    int cur = TexturesList.SelectedIndex;
                    int next = cur < 0 ? 0 : Math.Clamp(cur + delta, 0, texVm.Textures.Items.Count - 1);
                    TexturesList.SelectedIndex = next;
                    TexturesList.ScrollIntoView(texVm.Textures.Items[next]);
                    e.Handled = true;
                    return;
                }
            }
        }

        if (Vm is { } vm && (vm.IsExplorerMode || vm.IsAudioMode || vm.IsRadioMode) && e.Source is not TextBox && e.KeyModifiers == KeyModifiers.None)
        {
            var kb = KeybindingsStore.Shared;
            bool inTree = vm.IsExplorerMode && IsInside(e.Source, Tree);
            bool inAudioGroups = vm.IsAudioMode && IsInside(e.Source, AudioGroupList);
            bool inRadioBanks = vm.IsRadioMode && IsInside(e.Source, RadioBankList);
            bool inRadioSongs = vm.IsRadioMode && IsInside(e.Source, RadioSongList);
            bool inRadioStations = vm.IsRadioMode && IsInside(e.Source, RadioStationList);
            bool inRadioStationTracks = vm.IsRadioMode && IsInside(e.Source, RadioStationTrackList);
            bool inGroups = inTree || inAudioGroups;
            bool inLists = inGroups || inRadioBanks || inRadioSongs || inRadioStations || inRadioStationTracks;

            if (e.Key == kb.PlayPause && vm.AudioPreview.IsOpen)
            {
                if (vm.AudioPreview.IsVideoMode)
                {
                    if (vm.AudioPreview.CurrentRow is { } vr)
                        vm.Open(vr);
                }
                else
                {
                    vm.AudioPreview.TogglePlayStop();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == kb.ToggleMute && vm.AudioPreview.IsOpen && vm.AudioPreview.IsAudioMode)
            {
                vm.AudioPreview.ToggleMute();
                e.Handled = true;
                return;
            }

            bool isRight = e.Key == Key.Right || e.Key == kb.NextSubItem;
            bool isLeft = e.Key == Key.Left || e.Key == kb.PrevSubItem;

            if (isRight)
            {
                if (inGroups && e.Key == Key.Right)
                    return;
                if (vm.AudioPreview.IsOpen && vm.AudioPreview.IsAudioMode && !_audioPaneActive)
                    SetAudioPaneActive(true, focusControl: true);
                e.Handled = true;
                return;
            }
            if (isLeft)
            {
                if (inGroups && e.Key == Key.Left)
                    return;
                if (_audioPaneActive)
                    SetAudioPaneActive(false, focusControl: true);
                e.Handled = true;
                return;
            }

            bool isUp = e.Key == kb.PrevFile || e.Key == Key.Up;
            bool isDown = e.Key == kb.NextFile || e.Key == Key.Down;
            if (isUp || isDown)
            {
                if (inLists && e.Key is Key.Up or Key.Down)
                    return;
                int delta = isUp ? -1 : 1;
                if (_audioPaneActive && vm.AudioPreview.IsOpen && vm.AudioPreview.IsAudioMode)
                {
                    vm.AudioPreview.StepTrack(delta);
                    if (vm.AudioPreview.SelectedTrack is { } tr)
                        AudioPreviewTrackList.ScrollIntoView(tr);
                }
                else
                {
                    if (inLists)
                        SetAudioPaneActive(false, focusControl: true);
                    if (inRadioSongs || vm.Radio.IsSongsMode)
                        StepRadioSong(delta);
                    else if (inRadioBanks || vm.IsRadioMode)
                        StepRadioBank(delta);
                    else if (inAudioGroups || vm.IsAudioMode)
                        StepAudioFile(delta);
                    else
                        StepExplorerFile(delta);
                }
                e.Handled = true;
                return;
            }
        }
    }

    private static bool IsInside(object? source, Visual ancestor)
        => source is Visual v && (ReferenceEquals(v, ancestor) || v.GetVisualAncestors().Any(a => ReferenceEquals(a, ancestor)));

    private void SetAudioPaneActive(bool active, bool focusControl)
    {
        bool open = Vm?.AudioPreview.IsOpen == true;
        _audioPaneActive = active && open;
        UpdatePaneFocusVisuals();
        if (!focusControl) return;

        if (_audioPaneActive)
        {
            var ap = Vm!.AudioPreview;
            if (ap.SelectedTrack is null && ap.Tracks.Count > 0)
                ap.SelectedTrack = ap.Tracks[0];
            if (ap.SelectedTrack is { } tr)
            {
                AudioPreviewTrackList.ScrollIntoView(tr);
                int idx = ap.Tracks.IndexOf(tr);
                (idx >= 0 ? AudioPreviewTrackList.ContainerFromIndex(idx) as Control : null)?.Focus();
            }
            else
            {
                AudioPreviewTrackList.Focus();
            }
        }
        else
        {
            ListBox activeList = Vm?.IsRadioMode == true
                ? (Vm?.Radio.IsSongsMode == true
                    ? RadioSongList
                    : Vm?.Radio.IsStationPlaylistMode == true ? RadioStationTrackList : RadioBankList)
                : Vm?.IsAudioMode == true
                    ? AudioLibraryList
                    : Vm?.IsGalleryView == true ? GalleryList : List;
            if (activeList.SelectedIndex >= 0)
                (activeList.ContainerFromIndex(activeList.SelectedIndex) as Control ?? activeList).Focus();
            else
                activeList.Focus();
        }
    }

    private void UpdatePaneFocusVisuals()
    {
        bool openAudio = Vm?.ShowAudioPreviewPane == true && Vm.AudioPreview.IsAudioMode;
        ExplorerListFocusBar.Background = openAudio && !_audioPaneActive && Vm?.IsExplorerMode == true ? ActivePaneBrush : Brushes.Transparent;
        AudioListFocusBar.Background = openAudio && !_audioPaneActive && Vm?.IsAudioMode == true ? ActivePaneBrush : Brushes.Transparent;
        RadioListFocusBar.Background = openAudio && !_audioPaneActive && Vm?.IsRadioMode == true && Vm?.Radio.IsSongsMode != true ? ActivePaneBrush : Brushes.Transparent;
        RadioSongFocusBar.Background = openAudio && !_audioPaneActive && Vm?.IsRadioMode == true && Vm?.Radio.IsSongsMode == true ? ActivePaneBrush : Brushes.Transparent;
        AudioPreviewFocusBar.Background = openAudio && _audioPaneActive ? ActivePaneBrush : Brushes.Transparent;
    }

    private void UpdateAudioPaneColumnWidth(bool open)
    {
        if (MainContentGrid.ColumnDefinitions.Count < 3) return;
        var col = MainContentGrid.ColumnDefinitions[2];
        bool isModel = Vm?.ShowModelPreviewPane == true;

        if (col.ActualWidth >= 280)
        {
            if (_lastPreviewWasModel)
                _modelPaneWidth = col.ActualWidth;
            else
                _audioPaneWidth = col.ActualWidth;
        }

        if (open)
        {
            col.MinWidth = 280;
            double targetWidth;
            if (isModel)
            {
                if (_modelPaneWidth < 280)
                {
                    double viewportH = Math.Max(300, Bounds.Height - 230);
                    double maxW = Bounds.Width > 900 ? Bounds.Width * 0.48 : 560;
                    _modelPaneWidth = Math.Clamp(Math.Round(viewportH * (4.0 / 3.0)), 420, Math.Max(420, maxW));
                }
                targetWidth = _modelPaneWidth;
            }
            else
            {
                targetWidth = Math.Max(280, _audioPaneWidth);
            }
            col.Width = new GridLength(targetWidth, GridUnitType.Pixel);
            _lastPreviewWasModel = isModel;
        }
        else
        {
            col.MinWidth = 0;
            col.Width = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private void ScrubAudioToPointer(PointerEventArgs e)
    {
        if (Vm is not { AudioPreview.DurationSeconds: > 0 } vm || AudioTrackHit.Bounds.Width <= 1) return;
        double ratio = Math.Clamp(e.GetPosition(AudioTrackHit).X / AudioTrackHit.Bounds.Width, 0, 1);
        UpdateAudioTimelineByRatio(ratio);
        vm.AudioPreview.PreviewScrub(ratio * vm.AudioPreview.DurationSeconds);
    }

    private void UpdateAudioTimelineVisual()
    {
        if (Vm is not { AudioPreview: { } ap }) return;
        double ratio = ap.DurationSeconds > 0 ? Math.Clamp(ap.PositionSeconds / ap.DurationSeconds, 0, 1) : 0;
        UpdateAudioTimelineByRatio(ratio);
    }

    private void UpdateAudioTimelineByRatio(double ratio)
    {
        double w = AudioTrackHit.Bounds.Width;
        if (w <= 0) return;
        double x = Math.Clamp(ratio, 0, 1) * w;
        AudioTrackFill.Width = x;
        AudioTrackThumb.Margin = new Thickness(x - 5, 0, 0, 0);
    }

    private sealed record WinColumnSpec(
        string Label,
        Border Handle,
        Func<bool>? GetVisible,
        Action<bool>? SetVisible,
        Func<double> GetWidth,
        Action<double> SetWidth,
        double Min,
        double Max,
        Func<double?> ComputeFitWidth);

    private void AttachWinTableColumns(StackPanel headerBar, ListBox listBox, WinColumnSpec[] columns)
    {
        foreach (var col in columns)
            AttachWinColumnResizer(col);

        SyncHeaderScroll(listBox, headerBar);

        WinColumnSpec? clickedCol = null;
        headerBar.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(headerBar).Properties.IsRightButtonPressed) return;
            double x = e.GetPosition(headerBar).X;
            double acc = 0;
            clickedCol = null;
            foreach (var col in columns)
            {
                if (col.GetVisible is not null && !col.GetVisible()) continue;
                double w = col.GetWidth();
                if (x >= acc && x < acc + w)
                {
                    clickedCol = col;
                    break;
                }
                acc += w;
            }
        }, RoutingStrategies.Tunnel);

        var menu = new ContextMenu();
        var fitColItem = new MenuItem { Header = "Size Column to Fit" };
        fitColItem.Click += (_, _) =>
        {
            if (clickedCol is { } col && col.ComputeFitWidth() is { } w)
                col.SetWidth(w);
        };
        var fitAllItem = new MenuItem { Header = "Size All Columns to Fit" };
        fitAllItem.Click += (_, _) =>
        {
            foreach (var col in columns)
            {
                if (col.GetVisible is not null && !col.GetVisible()) continue;
                if (col.ComputeFitWidth() is { } w)
                    col.SetWidth(w);
            }
        };
        menu.Items.Add(fitColItem);
        menu.Items.Add(fitAllItem);
        menu.Items.Add(new Separator());

        var toggleItems = new System.Collections.Generic.List<(MenuItem Item, Func<bool> Get)>();
        foreach (var col in columns)
        {
            if (col.GetVisible is null || col.SetVisible is null) continue;
            var item = new MenuItem { Header = col.Label, ToggleType = MenuItemToggleType.CheckBox };
            item.Click += (_, _) => col.SetVisible(item.IsChecked);
            toggleItems.Add((item, col.GetVisible));
            menu.Items.Add(item);
        }

        menu.Opening += (_, _) =>
        {
            fitColItem.IsVisible = clickedCol is not null;
            if (clickedCol is not null)
                fitColItem.Header = $"Size \"{clickedCol.Label}\" to Fit";
            foreach (var (item, get) in toggleItems)
                item.IsChecked = get();
        };
        headerBar.ContextMenu = menu;
    }

    private void AttachWinColumnResizer(WinColumnSpec col)
    {
        bool dragging = false;
        double startX = 0;
        double startWidth = 0;

        col.Handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(col.Handle).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                if (col.ComputeFitWidth() is { } w)
                    col.SetWidth(w);
                e.Handled = true;
                return;
            }
            dragging = true;
            startX = e.GetPosition(this).X;
            startWidth = col.GetWidth();
            e.Pointer.Capture(col.Handle);
            e.Handled = true;
        };
        col.Handle.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            double dx = e.GetPosition(this).X - startX;
            col.SetWidth(Math.Clamp(startWidth + dx, col.Min, col.Max));
            e.Handled = true;
        };
        col.Handle.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            if (e.Pointer.Captured == col.Handle)
                e.Pointer.Capture(null);
            e.Handled = true;
        };
        col.Handle.PointerCaptureLost += (_, _) => dragging = false;
    }

    private static void SyncHeaderScroll(ListBox listBox, Control headerBar)
    {
        listBox.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<ScrollViewer>("PART_ScrollViewer") is not { } sv) return;
            sv.ScrollChanged += (_, _) =>
            {
                headerBar.RenderTransform = new TranslateTransform(-sv.Offset.X, 0);
            };
        };
    }

    private double? FitExplorerColumn(string header, Func<RowItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Rows.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Rows, selector, min, max, mono, extraPadding);
    }

    private double? FitRadioColumn(string header, Func<RadioStationTrack, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Radio.StationTracks.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Radio.StationTracks, selector, min, max, mono, extraPadding);
    }

    private double? FitFavoritesColumn(string header, Func<RowItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Favorites.Items.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Favorites.Items, selector, min, max, mono, extraPadding);
    }

    private double? FitModelsColumn(string header, Func<RowItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Models.Items.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Models.Items, selector, min, max, mono, extraPadding);
    }

    private double? FitTexturesColumn(string header, Func<RowItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Textures.Items.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Textures.Items, selector, min, max, mono, extraPadding);
    }

    private double? FitAudioColumn(string header, Func<AudioRowItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { AudioLibrary.Items.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.AudioLibrary.Items, selector, min, max, mono, extraPadding);
    }

    private double? FitRadioBankColumn(string header, Func<RadioBankItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Radio.Banks.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Radio.Banks, selector, min, max, mono, extraPadding);
    }

    private double? FitRadioSongColumn(string header, Func<RadioSongItem, string?> selector, double min, double max,
        bool mono = false, double extraPadding = 20)
    {
        if (Vm is not { Radio.Songs.Count: > 0 } vm) return null;
        return FitWidthToLongest(header, vm.Radio.Songs, selector, min, max, mono, extraPadding);
    }

    private static double FitWidthToLongest<T>(string header, IEnumerable<T> items, Func<T, string?> selector,
        double min, double max, bool mono = false, double extraPadding = 20)
    {
        string? longest = null;
        int bestLength = -1;
        foreach (var item in items)
        {
            var text = selector(item);
            if (string.IsNullOrEmpty(text)) continue;
            if (text.Length > bestLength)
            {
                bestLength = text.Length;
                longest = text;
            }
        }

        double headerWidth = MeasureTextWidth(header, mono, bold: true) + 22;
        double contentWidth = longest is null ? 0 : MeasureTextWidth(longest, mono, bold: false) + extraPadding;
        return Math.Clamp(Math.Ceiling(Math.Max(headerWidth, contentWidth)), min, max);
    }

    private static double MeasureTextWidth(string text, bool mono, bool bold)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var block = new TextBlock
        {
            Text = text,
            FontFamily = mono ? new FontFamily("Consolas") : FontFamily.Default,
            FontSize = mono ? 11 : 12.5,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        };
        block.Measure(Size.Infinity);
        return block.DesiredSize.Width;
    }

    private void StepExplorerFile(int delta)
    {
        if (Vm is not { } vm || vm.Rows.Count == 0) return;
        int cur = vm.SelectedRow is { } sr ? vm.Rows.IndexOf(sr) : -1;
        int idx = cur;
        if (idx < 0)
            idx = delta > 0 ? -1 : vm.Rows.Count;

        for (int step = idx + delta; step >= 0 && step < vm.Rows.Count; step += delta)
        {
            if (vm.Rows[step].IsFolder) continue;
            var target = vm.Rows[step];
            vm.SelectedRow = target;
            if (vm.IsGalleryView)
            {
                var grow = vm.GalleryRows.FirstOrDefault(r => r.Items.Contains(target));
                if (grow is not null)
                    GalleryList.ScrollIntoView(grow);
            }
            else
            {
                List.ScrollIntoView(target);
            }
            break;
        }
    }

    private void StepAudioFile(int delta)
    {
        if (Vm is not { } vm || vm.AudioLibrary.Items.Count == 0) return;
        var items = vm.AudioLibrary.Items;
        int cur = vm.AudioLibrary.SelectedItem is { } si ? items.IndexOf(si) : -1;
        int next = cur < 0 ? (delta > 0 ? 0 : items.Count - 1) : Math.Clamp(cur + delta, 0, items.Count - 1);
        var target = items[next];
        vm.AudioLibrary.SelectedItem = target;
        AudioLibraryList.SelectedItem = target;
        AudioLibraryList.ScrollIntoView(target);
    }

    private void StepRadioBank(int delta)
    {
        if (Vm is not { } vm || vm.Radio.Banks.Count == 0) return;
        var items = vm.Radio.Banks;
        int cur = vm.Radio.SelectedBank is { } sb ? items.IndexOf(sb) : -1;
        int next = cur < 0 ? (delta > 0 ? 0 : items.Count - 1) : Math.Clamp(cur + delta, 0, items.Count - 1);
        var target = items[next];
        vm.Radio.SelectedBank = target;
        RadioBankList.SelectedItem = target;
        RadioBankList.ScrollIntoView(target);
    }

    private void StepRadioSong(int delta)
    {
        if (Vm is not { } vm || vm.Radio.Songs.Count == 0) return;
        var items = vm.Radio.Songs;
        int cur = vm.Radio.SelectedSong is { } ss ? items.IndexOf(ss) : -1;
        int next = cur < 0 ? (delta > 0 ? 0 : items.Count - 1) : Math.Clamp(cur + delta, 0, items.Count - 1);
        var target = items[next];
        vm.Radio.SelectedSong = target;
        RadioSongList.SelectedItem = target;
        RadioSongList.ScrollIntoView(target);
    }

    private async Task PickRadVideoAsync()
    {
        if (Vm is not { } vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select radvideo64.exe",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("RAD Video Tools") { Patterns = ["radvideo64.exe", "*.exe"] },
            ],
        });
        if (files.Count == 0) return;
        if (files[0].TryGetLocalPath() is not { } path)
        {
            vm.Status = "Pick an executable on a local or mapped drive.";
            return;
        }
        ToolPaths.SetRadVideoPath(path);
        vm.Status = $"Saved video decoder: {path}";
    }

    private void ShowViewer(PreviewViewModel vm)
    {
        var w = new ViewerWindow { DataContext = vm };
        w.Show(this);
    }

    private void Properties()
    {
        if (Vm is not { } vm) return;
        var row = List.SelectedItem as RowItem ?? (vm.CurrentNode is { } n ? RowItem.ForFolder(n) : null);
        vm.ShowProperties(row);
    }

    private bool _autoScanAfterFolderPick;
    private bool _indexPromptShown;

    private async Task ShowFirstLaunchPromptAsync()
    {
        if (Vm is null) return;
        var choice = await IndexPromptDialog.ForFirstLaunch().ShowDialog<IndexPromptChoice?>(this);
        if (choice == IndexPromptChoice.SelectFolderAndScan)
        {
            _autoScanAfterFolderPick = true;
            await PickGameFolderAsync();
            _autoScanAfterFolderPick = false;
        }
        else if (choice == IndexPromptChoice.SelectFolderOnly)
        {
            _indexPromptShown = true;
            await PickGameFolderAsync();
        }
    }

    private async Task ShowIndexScanPromptAsync(int archiveCount)
    {
        if (Vm is not { HasIndex: false } vm) return;
        if (_autoScanAfterFolderPick)
        {
            _autoScanAfterFolderPick = false;
            _indexPromptShown = true;
            vm.BuildIndexCommand.Execute(null);
            return;
        }
        if (_indexPromptShown) return;
        _indexPromptShown = true;

        var choice = await IndexPromptDialog.ForUnindexedFolder(archiveCount).ShowDialog<IndexPromptChoice?>(this);
        if (choice == IndexPromptChoice.BuildIndexNow)
            vm.BuildIndexCommand.Execute(null);
    }

    private async Task PickGameFolderAsync()
    {
        if (Vm is not { } vm) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Game folder (contains the .rpf archives)",
                AllowMultiple = false,
            });
            if (folders.Count == 0) return;
            if (folders[0].TryGetLocalPath() is not { } path)
            {
                vm.Status = "Pick a folder on a local or mapped drive.";
                return;
            }
            await vm.OpenGameFolderAsync(path);
        }
        catch (Exception ex)
        {
            CrashLog.Write("open game folder", ex);
            vm.Status = $"Cannot open the folder: {ex.Message} (details in {CrashLog.PathName})";
        }
    }

    private async Task<string?> PickOutputFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task BatchExportConvertedAsync()
    {
        if (Vm is not { } vm) return;
        var rows = vm.IsGalleryView
            ? (vm.SelectedRow is { } sr ? new System.Collections.Generic.List<RowItem> { sr } : [])
            : (List.SelectedItems?.OfType<RowItem>().ToList() ?? []);
        if (rows.Count == 0 && vm.SelectedRow is { } fallback)
            rows.Add(fallback);
        if (rows.Count == 0)
        {
            vm.Status = "Select one or more files to export.";
            return;
        }
        if (await PickOutputFolderAsync("Batch Export Converted to Folder") is { } dir)
            await vm.BatchExportConvertedAsync(rows, dir);
    }

    private async Task LoadHashNamesAsync()
    {
        if (Vm is not { } vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load Hash Names Dictionary",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Hash Name Lists") { Patterns = ["*.txt", "*.csv", "*.list", "*.json"] },
                new FilePickerFileType("All Files") { Patterns = ["*.*"] },
            ],
        });
        if (files.Count == 0) return;
        if (files[0].TryGetLocalPath() is not { } path)
        {
            vm.Status = "Pick a file on a local or mapped drive.";
            return;
        }
        vm.LoadHashNames(path);
    }

    private async Task ExtractAsync()
    {
        if (Vm is not { } vm) return;
        var rows = List.SelectedItems?.OfType<RowItem>().ToList() ?? [];
        if (rows.Count == 0) return;
        if (await PickOutputFolderAsync("Extract to folder") is { } dir)
            await vm.ExtractRawAsync(rows, dir);
    }

    private async Task ExportTexturesAsync()
    {
        if (Vm is not { } vm) return;
        if (await PickOutputFolderAsync("Export all textures to folder") is { } dir)
            await vm.ExportAllTexturesAsync(dir);
    }

    private async Task ExportAllAudioFromSelectedArchiveAsync()
    {
        if (Vm is not { } vm) return;
        string? archive = null;
        if (vm.IsAudioMode
            && (AudioLibraryList.SelectedItem as AudioRowItem ?? vm.AudioLibrary.SelectedItem) is { } audioItem)
            archive = audioItem.Entry.Archive;
        if (archive is null && Tree.IsVisible && Tree.SelectedItem is TreeNode { Archive: { } treeArchive })
            archive = treeArchive;
        if (archive is null && vm.SelectedRow?.Entry is { } selectedEntry)
            archive = selectedEntry.Archive;
        if (archive is null && (AudioLibraryList.SelectedItem as AudioRowItem ?? vm.AudioLibrary.SelectedItem) is { } item)
            archive = item.Entry.Archive;
        if (archive is null)
        {
            vm.Status = "Select an archive or audio entry first.";
            return;
        }
        if (await PickOutputFolderAsync($"Export all audio from {Path.GetFileName(archive)}") is { } dir)
            await vm.ExportAllAudioFromArchiveAsync(archive, dir);
    }

    private async Task ExportAllTexturesFromSelectedArchiveAsync()
    {
        if (Vm is not { } vm) return;
        if (Tree.SelectedItem is TreeNode { Store: { } store })
        {
            if (await PickOutputFolderAsync($"Export all textures from {Path.GetFileName(store.Path)}") is { } storeDir)
                await vm.ExportAllTexturesFromStoreAsync(store, storeDir);
            return;
        }
        if (vm.SelectedRow is { Store: { } rowStore })
        {
            if (await PickOutputFolderAsync($"Export all textures from {Path.GetFileName(rowStore.Path)}") is { } rowDir)
                await vm.ExportAllTexturesFromStoreAsync(rowStore, rowDir);
            return;
        }

        string? archive = Tree.SelectedItem is TreeNode { Archive: { } treeArchive }
            ? treeArchive
            : vm.SelectedRow?.Entry?.Archive;
        if (archive is null)
        {
            vm.Status = "Select an archive first.";
            return;
        }
        if (await PickOutputFolderAsync($"Export all textures from {Path.GetFileName(archive)}") is { } dir)
            await vm.ExportAllTexturesFromArchiveAsync(archive, dir);
    }

    private async Task ExportPedAsync()
    {
        if (Vm is not { } vm || !vm.Peds.HasMeshes) return;
        var name = vm.Peds.SuggestedExportName();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Ped as glTF Binary",
            SuggestedFileName = name,
            DefaultExtension = "glb",
        });
        if (file?.TryGetLocalPath() is { } path)
            await vm.Peds.ExportGlbAsync(path);
    }

    private RowItem? ActiveSelectedRow()
    {
        if (Vm is not { } vm) return null;
        if (vm.IsFavoritesMode) return FavList.SelectedItem as RowItem;
        if (vm.IsRadioMode)
            return vm.Radio.IsSongsMode
                ? vm.Radio.SelectedSong?.BankRow
                : (RadioBankList.SelectedItem as RadioBankItem ?? vm.Radio.SelectedBank)?.Row;
        if (vm.IsVideoMode) return (VideoLibraryList.SelectedItem as VideoLibraryItem ?? vm.Videos.SelectedItem)?.Row;
        if (vm.IsAudioMode) return (AudioLibraryList.SelectedItem as AudioRowItem ?? vm.AudioLibrary.SelectedItem)?.Row;
        if (vm.IsModelsMode) return ModelsList.SelectedItem as RowItem;
        if (vm.IsTexturesMode) return TexturesList.SelectedItem as RowItem ?? vm.Textures.SelectedItem;
        return vm.SelectedRow;
    }

    private async Task EditTreeNoteAsync(TreeNode? node)
    {
        if (Vm is not { } vm || node is null) return;
        var dlg = new FavoriteDialog(node.Note ?? string.Empty, node.Name, !string.IsNullOrWhiteSpace(node.Note))
        {
            Title = "Archive / Folder Note",
        };
        var res = await dlg.ShowDialog<FavoriteDialogResult?>(this);
        if (res is null) return;
        if (res.Action == FavoriteDialogAction.Save)
            vm.SetNodeNote(node, res.Label);
        else if (res.Action == FavoriteDialogAction.Remove)
            vm.SetNodeNote(node, null);
    }

    private void PopulateColorMenu(MenuItem parent)
    {
        foreach (var (name, hex) in PresetStore.ColorOptions)
        {
            var colorHex = hex;
            var mi = new MenuItem
            {
                Header = name,
                Icon = new Border
                {
                    Width = 10,
                    Height = 10,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(Color.Parse(colorHex)),
                },
            };
            mi.Click += (_, _) => ApplyColorToSelected(colorHex);
            parent.Items.Add(mi);
        }
        parent.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Clear Color" };
        clear.Click += (_, _) => ApplyColorToSelected(null);
        parent.Items.Add(clear);
    }

    private void PopulatePresetsMenus()
    {
        PopulatePresetsMenu(MenuPresets);
        PopulatePresetsMenu(CtxPresets);
        PopulatePresetsMenu(AudioCtxPresets);
        PopulatePresetsMenu(RadioCtxPresets);
        PopulatePresetsMenu(ModelCtxPresets);
        PopulatePresetsMenu(TextureCtxPresets);
    }

    private void PopulatePresetsMenu(MenuItem parent)
    {
        parent.Items.Clear();
        var presets = PresetStore.Shared.Presets;
        if (presets.Count == 0)
        {
            parent.Items.Add(new MenuItem { Header = "(No presets yet)", IsEnabled = false });
        }
        else
        {
            foreach (var preset in presets)
            {
                var captured = preset;
                var header = string.IsNullOrWhiteSpace(preset.Keybind)
                    ? preset.Name
                    : $"{preset.Name}  [{preset.Keybind}]";
                var mi = new MenuItem { Header = header };
                if (!string.IsNullOrWhiteSpace(preset.ColorHex) && preset.ColorHex != PresetStore.ClearColorToken)
                {
                    mi.Icon = new Border
                    {
                        Width = 10,
                        Height = 10,
                        CornerRadius = new CornerRadius(2),
                        Background = new SolidColorBrush(Color.Parse(preset.ColorHex)),
                    };
                }
                mi.Click += (_, _) => ApplyPresetToSelected(captured);
                parent.Items.Add(mi);
            }
        }
        parent.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage Presets..." };
        manage.Click += async (_, _) => await new PresetsDialog().ShowDialog(this);
        parent.Items.Add(manage);
    }

    private System.Collections.Generic.List<RowItem> SelectedActionRows()
    {
        if (Vm is not { } vm) return [];
        System.Collections.Generic.List<RowItem> rows = vm.IsRadioMode
            ? (vm.Radio.IsSongsMode
                ? (vm.Radio.SelectedSong?.BankRow is { } songBank ? [songBank] : [])
                : (RadioBankList.SelectedItems?.OfType<RadioBankItem>().Select(a => a.Row).ToList() ?? []))
            : vm.IsAudioMode
                ? (AudioLibraryList.SelectedItems?.OfType<AudioRowItem>().Select(a => a.Row).ToList() ?? [])
                : vm.IsModelsMode
                    ? (ModelsList.SelectedItems?.OfType<RowItem>().ToList() ?? [])
                : vm.IsTexturesMode
                    ? (TexturesList.SelectedItems?.OfType<RowItem>().ToList() ?? [])
                : vm.IsExplorerMode && !vm.IsGalleryView
                    ? (List.SelectedItems?.OfType<RowItem>().ToList() ?? [])
                    : (ActiveSelectedRow() is { } r ? [r] : []);
        if (rows.Count == 0 && ActiveSelectedRow() is { } fallback)
            rows.Add(fallback);
        return rows;
    }

    private void ApplyColorToSelected(string? hexColor)
    {
        if (Vm is not { } vm) return;
        var rows = SelectedActionRows();
        if (rows.Count > 0)
            vm.BatchSetColor(rows, hexColor);
    }

    private void ApplyPresetToSelected(TagPreset preset)
    {
        if (Vm is not { } vm) return;
        var rows = SelectedActionRows();
        if (rows.Count == 0)
        {
            vm.Status = $"Select one or more items first to apply '{preset.Name}'.";
            return;
        }
        vm.ApplyPreset(rows, preset);
    }

    private void PopulateTagVisibilityMenu()
    {
        var settings = TagVisibilitySettings.Shared;
        MenuTagVisibility.Items.Clear();

        var manage = new MenuItem { Header = "_Manage Tag Packs & Labels..." };
        manage.Click += (_, _) => OpenPreferencesWindow(PreferencesSection.TagPacks);
        MenuTagVisibility.Items.Add(manage);

        MenuTagVisibility.Items.Add(new Separator());

        var showNames = new MenuItem
        {
            Header = "Show Custom _Names",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = settings.ShowCustomNames,
        };
        showNames.Click += (_, _) => settings.ShowCustomNames = showNames.IsChecked;
        MenuTagVisibility.Items.Add(showNames);

        var showColors = new MenuItem
        {
            Header = "Show _Color Tags",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = settings.ShowColorTags,
        };
        showColors.Click += (_, _) => settings.ShowColorTags = showColors.IsChecked;
        MenuTagVisibility.Items.Add(showColors);
    }

    private PreferencesWindow? _preferencesWindow;

    private void ClearThumbnailCache()
    {
        if (Vm is not { } vm) return;
        int removed = vm.Thumbnails.ClearDiskCache();
        vm.Status = removed > 0
            ? $"Cleared thumbnail cache ({removed:N0} cached file(s) removed)."
            : "Thumbnail cache is already empty.";
    }

    private void OpenPreferencesWindow(PreferencesSection section = PreferencesSection.Appearance)
    {
        if (Vm is not { } vm) return;
        if (_preferencesWindow is { IsVisible: true } existing)
        {
            existing.SelectSection(section);
            existing.Activate();
            return;
        }
        var callbacks = new PreferencesCallbacks(
            ImportTagPackAsync: () => ImportTagPackAsync(),
            ExportTagPackAsync: () => ExportTagPackAsync(),
            LoadHashNamesAsync: () => LoadHashNamesAsync(),
            SetupRadVideoAsync: async () => await new RadVideoSetupDialog().ShowDialog(this),
            ClearThumbCache: ClearThumbnailCache,
            OpenPresetsEditorAsync: async () => await new PresetsDialog().ShowDialog(this),
            OpenChangelogAsync: async () => await new ChangelogDialog().ShowDialog(this));

        var win = new PreferencesWindow(vm, callbacks, section);
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_preferencesWindow, win))
                _preferencesWindow = null;
        };
        _preferencesWindow = win;
        win.Show(this);
    }

    private Window? _transcriptPopoutWindow;

    private void OpenVideoTranscriptPopout()
    {
        if (Vm is not { } vm) return;
        if (_transcriptPopoutWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }

        var ap = vm.AudioPreview;

        var titleText = new TextBlock
        {
            FontSize = 14,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
        };
        titleText.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(AudioPreviewViewModel.Title)));

        var badgeText = new TextBlock
        {
            FontSize = 11,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
        };
        badgeText.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(AudioPreviewViewModel.VideoTranscriptBadge)));

        var keywordsText = new TextBlock
        {
            FontSize = 11,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.78,
        };
        keywordsText.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(AudioPreviewViewModel.VideoTranscriptKeywords)));

        var langBtn = new Button
        {
            Height = 24,
            Padding = new Avalonia.Thickness(8, 0),
            FontSize = 11,
            Command = ap.ToggleOriginalTranscriptCommand,
        };
        langBtn.Classes.Add("compact");
        langBtn.Bind(Button.ContentProperty, new Avalonia.Data.Binding(nameof(AudioPreviewViewModel.OriginalTranscriptButtonText)));
        langBtn.Bind(Avalonia.Visual.IsVisibleProperty, new Avalonia.Data.Binding(nameof(AudioPreviewViewModel.HasVideoTranscriptTranslation)));

        var copyBtn = new Button
        {
            Content = "Copy",
            Height = 24,
            Padding = new Avalonia.Thickness(10, 0),
            FontSize = 11,
        };
        copyBtn.Classes.Add("compact");
        copyBtn.Click += async (_, _) =>
        {
            if (ap.VideoTranscriptDisplayText is { Length: > 0 } text && Clipboard is { } cb)
            {
                await cb.SetTextAsync(text);
                vm.Status = "Copied video transcript to clipboard.";
            }
        };

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 6,
        };
        headerRow.Children.Add(titleText);
        Grid.SetColumn(langBtn, 1);
        headerRow.Children.Add(langBtn);
        Grid.SetColumn(copyBtn, 2);
        headerRow.Children.Add(copyBtn);

        var headerStack = new StackPanel { Spacing = 4, Margin = new Avalonia.Thickness(0, 0, 0, 10) };
        headerStack.Children.Add(headerRow);
        headerStack.Children.Add(badgeText);
        headerStack.Children.Add(keywordsText);
        DockPanel.SetDock(headerStack, Dock.Top);

        var transcriptBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 13,
            BorderThickness = new Avalonia.Thickness(1),
            Padding = new Avalonia.Thickness(10, 8),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(transcriptBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        transcriptBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(AudioPreviewViewModel.VideoTranscriptDisplayText)));

        var rootDock = new DockPanel { Margin = new Avalonia.Thickness(14) };
        rootDock.Children.Add(headerStack);
        rootDock.Children.Add(transcriptBox);

        var win = new Window
        {
            Title = "Video Transcript",
            Width = 540,
            Height = 580,
            MinWidth = 360,
            MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            DataContext = ap,
            Content = rootDock,
        };
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_transcriptPopoutWindow, win))
                _transcriptPopoutWindow = null;
        };
        _transcriptPopoutWindow = win;
        win.Show(this);
    }

    private async Task ExportTagPackAsync()
    {
        if (Vm is not { } vm) return;
        var dlg = TagPackDialog.ForExport(vm.FavoritesStore, PresetStore.Shared);
        var opts = await dlg.ShowDialog<TagPackExportOptions?>(this);
        if (opts is null) return;

        IReadOnlySet<string>? allowedKeys = vm.GetKeysForCategory(opts.CategoryKey);
        var pack = TagPackService.BuildExport(
            vm.FavoritesStore,
            PresetStore.Shared,
            opts.IncludeLabels,
            opts.IncludeColors,
            opts.IncludeNotes,
            opts.IncludePresets,
            allowedKeys,
            opts.CategoryKey is null ? null : opts.CategoryLabel);

        int total = (pack.Labels?.Count ?? 0) + (pack.Colors?.Count ?? 0) + (pack.Notes?.Count ?? 0) + (pack.Presets?.Count ?? 0);
        if (total == 0)
        {
            vm.Status = "Nothing matching the selected options to export.";
            return;
        }

        var suggested = opts.CategoryKey is null
            ? "crabforge-tags.json"
            : $"crabforge-tags-{opts.CategoryKey.ToLowerInvariant()}.json";

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Labels & Colors",
            SuggestedFileName = suggested,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON Tag Pack") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;

        try
        {
            TagPackService.SaveToFile(path, pack);
            vm.Status = $"Exported {pack.Labels?.Count ?? 0} label(s), {pack.Colors?.Count ?? 0} color(s), {pack.Notes?.Count ?? 0} note(s), {pack.Presets?.Count ?? 0} preset(s).";
        }
        catch (Exception ex)
        {
            vm.Status = $"Export failed: {ex.Message}";
        }
    }

    private async Task ImportTagPackAsync()
    {
        if (Vm is not { } vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Labels & Colors",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JSON Tag Pack") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;

        TagPack? pack;
        try
        {
            pack = TagPackService.LoadFromFile(path);
        }
        catch (Exception ex)
        {
            vm.Status = $"Could not read tag pack: {ex.Message}";
            return;
        }
        if (pack is null)
        {
            vm.Status = "Selected file is not a valid CrabForge tag pack.";
            return;
        }

        var dlg = TagPackDialog.ForImport(pack, Path.GetFileName(path));
        var opts = await dlg.ShowDialog<TagPackImportOptions?>(this);
        if (opts is null) return;

        if (opts.LoadAsTogglePack)
        {
            var installed = TagPackOverlayStore.Shared.InstallPack(
                pack,
                Path.GetFileName(path),
                opts.ImportLabels,
                opts.ImportColors,
                opts.ImportNotes,
                opts.ImportTranscripts);

            int pCount = 0;
            if (opts.ImportPresets && pack.Presets is { Count: > 0 })
            {
                (_, _, _, pCount) = TagPackService.ApplyImport(
                    pack,
                    vm.FavoritesStore,
                    PresetStore.Shared,
                    overwriteExisting: false,
                    importLabels: false,
                    importColors: false,
                    importNotes: false,
                    importPresets: true);
            }

            vm.Status = $"Loaded tag pack '{installed.Name}' ({installed.LabelCount} labels, {installed.ColorCount} colors, {installed.NoteCount} notes, {installed.TranscriptCount} transcripts, {pCount} presets).";
            return;
        }

        var (l, c, n, p) = TagPackService.ApplyImport(
            pack,
            vm.FavoritesStore,
            PresetStore.Shared,
            opts.OverwriteExisting,
            opts.ImportLabels,
            opts.ImportColors,
            opts.ImportNotes,
            opts.ImportPresets);

        vm.Status = $"Imported {l} label(s), {c} color(s), {n} note(s), {p} preset(s).";
    }

    private void OpenFindInListBar()
    {
        if (Vm is not { IsExplorerMode: true }) return;
        FindInListBar.IsVisible = true;
        UpdateFindMatches(jumpToNearest: false);
        FindInListBox.Focus();
        FindInListBox.SelectAll();
    }

    private void CloseFindInListBar()
    {
        FindInListBar.IsVisible = false;
        _findMatchIndices.Clear();
        _findMatchPos = -1;
        FindInListStatus.Text = string.Empty;
        if (Vm is { IsGalleryView: false })
            List.Focus();
    }

    private void UpdateFindMatches(bool jumpToNearest)
    {
        _findMatchIndices.Clear();
        _findMatchPos = -1;

        var needle = FindInListBox.Text?.Trim();
        if (Vm is not { } vm || string.IsNullOrEmpty(needle))
        {
            FindInListStatus.Text = string.Empty;
            return;
        }

        var rows = vm.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || r.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(r.ResolvedName) && r.ResolvedName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.Offset) && r.Offset.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            {
                _findMatchIndices.Add(i);
            }
        }

        if (_findMatchIndices.Count == 0)
        {
            FindInListStatus.Text = "0 matches";
            return;
        }

        if (jumpToNearest)
        {
            int curRow = Math.Max(0, List.SelectedIndex);
            int hit = _findMatchIndices.FindIndex(idx => idx >= curRow);
            _findMatchPos = hit >= 0 ? hit : 0;
            SelectFindMatchAt(_findMatchPos);
        }
        else
        {
            FindInListStatus.Text = $"{_findMatchIndices.Count:N0} match(es)";
        }
    }

    private void JumpToFindMatch(int delta)
    {
        if (_findMatchIndices.Count == 0)
        {
            UpdateFindMatches(jumpToNearest: true);
            return;
        }
        _findMatchPos = (_findMatchPos + delta) % _findMatchIndices.Count;
        if (_findMatchPos < 0) _findMatchPos += _findMatchIndices.Count;
        SelectFindMatchAt(_findMatchPos);
    }

    private void SelectFindMatchAt(int matchPos)
    {
        if (Vm is not { } vm || matchPos < 0 || matchPos >= _findMatchIndices.Count)
            return;

        int rowIdx = _findMatchIndices[matchPos];
        if (rowIdx < 0 || rowIdx >= vm.Rows.Count)
            return;

        var row = vm.Rows[rowIdx];
        ScrollToRow(row, rowIdx);
        FindInListStatus.Text = $"{matchPos + 1:N0} / {_findMatchIndices.Count:N0}";
    }

    private void ScrollToRow(RowItem row, int rowIdx = -1)
    {
        if (Vm is not { } vm) return;
        vm.SelectedRow = row;
        if (vm.IsGalleryView)
        {
            int idx = rowIdx >= 0 ? rowIdx : vm.Rows.IndexOf(row);
            int gIdx = idx >= 0 ? idx / Math.Max(1, vm.GalleryColumns) : -1;
            if (gIdx >= 0 && gIdx < vm.GalleryRows.Count)
                GalleryList.ScrollIntoView(vm.GalleryRows[gIdx]);
        }
        else
        {
            List.SelectedItem = row;
            List.ScrollIntoView(row);
        }
    }

    private async Task RevealSelectedInArchiveAsync()
    {
        if (Vm is not { } vm) return;
        var row = ActiveSelectedRow();
        if (await vm.RevealInArchiveAsync(row) is { } revealed)
            ScrollToRow(revealed);
    }

    private async Task RenameSelectedAsync()
    {
        if (Vm is not { } vm) return;
        if ((vm.IsExplorerMode && !vm.IsGalleryView) || vm.IsModelsMode || vm.IsTexturesMode || vm.IsAudioMode || vm.IsRadioMode)
        {
            var selected = SelectedActionRows();
            if (selected.Count > 1)
            {
                var dlg = FavoriteDialog.ForBatchRename(selected.Count);
                var res = await dlg.ShowDialog<FavoriteDialogResult?>(this);
                if (res is null) return;
                if (res.Action == FavoriteDialogAction.Save)
                    vm.BatchSetCustomLabels(selected, res.Label);
                else if (res.Action == FavoriteDialogAction.Remove)
                    vm.BatchSetCustomLabels(selected, null);
                return;
            }
        }
        await RenameRowAsync(ActiveSelectedRow());
    }

    private async Task RenameRowAsync(RowItem? row)
    {
        if (Vm is not { } vm || row is null) return;
        if (row.Folder is { } folder)
        {
            await EditTreeNoteAsync(folder);
            return;
        }
        var key = FavoritesStore.KeyOf(row, vm.FolderPath);
        if (string.IsNullOrEmpty(key)) return;
        var current = vm.FavoritesStore.TryGet(key)?.Label ?? vm.FavoritesStore.GetLabel(key) ?? string.Empty;
        bool hasCustom = !string.IsNullOrWhiteSpace(current) && !current.Equals(row.Name, StringComparison.Ordinal);
        var dlg = FavoriteDialog.ForRename(current, row.Name, hasCustom);
        var res = await dlg.ShowDialog<FavoriteDialogResult?>(this);
        if (res is null) return;
        if (res.Action == FavoriteDialogAction.Save)
            vm.SetCustomLabel(row, res.Label);
        else if (res.Action == FavoriteDialogAction.Remove)
            vm.SetCustomLabel(row, null);
    }

    private async Task FavoriteRowAsync(RowItem? row)
    {
        if (Vm is not { } vm || row is null) return;
        if (row.Folder is { } folder)
        {
            await EditTreeNoteAsync(folder);
            return;
        }
        var key = FavoritesStore.KeyOf(row, vm.FolderPath);
        if (string.IsNullOrEmpty(key)) return;
        var existing = vm.FavoritesStore.TryGet(key);
        var initial = existing?.Label ?? vm.FavoritesStore.GetLabel(key) ?? row.Name;
        var dlg = new FavoriteDialog(initial, row.Name, existing is not null);
        var res = await dlg.ShowDialog<FavoriteDialogResult?>(this);
        if (res is null) return;
        if (res.Action == FavoriteDialogAction.Save)
            vm.SetFavorite(row, res.Label);
        else if (res.Action == FavoriteDialogAction.Remove)
            vm.RemoveFavorite(row);
    }

    private void UnfavoriteRow(RowItem? row)
    {
        if (Vm is not { } vm || row is null || row.IsFolder) return;
        vm.RemoveFavorite(row);
    }

    private async Task ExportRadioStationWavsAsync()
    {
        if (Vm is not { } vm) return;
        if (vm.Radio.SelectedBank is null)
        {
            vm.Status = "Select a radio bank first.";
            return;
        }
        if (await PickOutputFolderAsync("Export station WAVs to folder") is { } dir)
            await vm.Radio.ExportStationWavsAsync(dir);
    }

    private async Task ExportSimulationMixAsync()
    {
        if (Vm?.Radio is not { } radio) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Simulated Radio Mix",
            SuggestedFileName = "radio-mix.wav",
            DefaultExtension = "wav",
        });
        if (file?.TryGetLocalPath() is { } path)
            await radio.ExportSimulationMixAsync(path);
    }

    private async Task ImportRadioCatalogAsync()
    {
        if (Vm is not { } vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Radio Pack or Catalog JSON",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Radio Pack / Catalog JSON") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;

        try
        {
            string rawJson = await File.ReadAllTextAsync(path);
            using var doc = System.Text.Json.JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                vm.Status = "Selected file is not a valid radio pack or catalog JSON.";
                return;
            }

            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RageForge");
            Directory.CreateDirectory(appDir);

            // 1. Full CrabForge Radio Pack bundle (catalog + host_links + correlations + transcripts)
            if (root.TryGetProperty("format", out var fmtEl)
                && fmtEl.ValueKind == System.Text.Json.JsonValueKind.String
                && string.Equals(fmtEl.GetString(), "crabforge-radio-pack-v1", StringComparison.OrdinalIgnoreCase))
            {
                var parts = new List<string>();
                RageForge.Core.Audio.RadioCatalogData? importedCatalog = null;

                if (root.TryGetProperty("catalog", out var catEl) && catEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    await File.WriteAllTextAsync(RadioCatalogStore.UserCatalogPath, catEl.GetRawText());
                    importedCatalog = RadioCatalogStore.ImportFromFile(RadioCatalogStore.UserCatalogPath);
                    parts.Add("catalog");
                }
                if (root.TryGetProperty("host_links", out var linksEl) && linksEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    await File.WriteAllTextAsync(RageForge.Core.Audio.RadioHostLinksData.DefaultPath, linksEl.GetRawText());
                    parts.Add("intros/outros");
                }
                if (root.TryGetProperty("correlations", out var corrEl) && corrEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    await File.WriteAllTextAsync(RageForge.Core.Audio.RadioHostLinksData.DefaultCorrelationsPath, corrEl.GetRawText());
                    parts.Add("ads/stingers/news");
                }
                if (root.TryGetProperty("transcripts", out var trEl) && trEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    await File.WriteAllTextAsync(Path.Combine(appDir, "radio_transcripts.json"), trEl.GetRawText());
                    parts.Add("transcripts");
                }

                if (parts.Count == 0)
                {
                    vm.Status = "Radio pack contained no recognized radio sections.";
                    return;
                }

                if (importedCatalog is not null)
                    vm.Radio.ReloadCatalog(importedCatalog);
                else
                    vm.Radio.ReloadHostLinks();

                vm.Status = $"Imported Radio Pack ({string.Join(" + ", parts)}) — live reloaded!";
                return;
            }

            // 2. Single radio_host_links.json
            if (root.TryGetProperty("links", out var singleLinks) && singleLinks.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                File.Copy(path, RageForge.Core.Audio.RadioHostLinksData.DefaultPath, overwrite: true);
                vm.Radio.ReloadHostLinks();
                vm.Status = $"Imported DJ song intros/outros ({singleLinks.GetArrayLength()} links) — live reloaded!";
                return;
            }

            // 3. Single radio_correlations.json
            if (root.TryGetProperty("matches", out var singleMatches) && singleMatches.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                File.Copy(path, RageForge.Core.Audio.RadioHostLinksData.DefaultCorrelationsPath, overwrite: true);
                vm.Radio.ReloadHostLinks();
                vm.Status = $"Imported radio correlations ({singleMatches.GetArrayLength()} clips) — live reloaded!";
                return;
            }

            // 4. Single radio_catalog.json (backwards compatible)
            var imported = RadioCatalogStore.ImportFromFile(path);
            if (imported is null)
            {
                vm.Status = "Selected file is not a valid radio pack or catalog JSON.";
                return;
            }
            vm.Radio.ReloadCatalog(imported);
        }
        catch (Exception ex)
        {
            vm.Status = $"Could not import radio pack: {ex.Message}";
        }
    }

    private void ScrollRadioDebugLogToBottom()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (RadioSimDebugLogBox.Text is { Length: > 0 } txt)
                RadioSimDebugLogBox.CaretIndex = txt.Length;
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async Task ExportRadioCatalogAsync()
    {
        if (Vm is not { } vm) return;
        string appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RageForge");

        string catPath = RadioCatalogStore.UserCatalogPath;
        string linksPath = RageForge.Core.Audio.RadioHostLinksData.DefaultPath;
        string corrPath = RageForge.Core.Audio.RadioHostLinksData.DefaultCorrelationsPath;
        string transPath = Path.Combine(appDir, "radio_transcripts.json");

        if (!File.Exists(catPath) && !File.Exists(linksPath) && !File.Exists(corrPath))
        {
            vm.Status = "No local radio catalog or host links found to export.";
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Complete Radio Pack JSON",
            SuggestedFileName = "crabforge-radio-pack.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("CrabForge Radio Pack JSON") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is not { } dest) return;

        try
        {
            var included = new List<string>();
            await using var fs = File.Create(dest);
            await using var writer = new System.Text.Json.Utf8JsonWriter(fs, new System.Text.Json.JsonWriterOptions { Indented = true });
            writer.WriteStartObject();
            writer.WriteString("format", "crabforge-radio-pack-v1");

            async Task WriteSectionAsync(string propName, string sourcePath, string label)
            {
                if (!File.Exists(sourcePath)) return;
                string json = await File.ReadAllTextAsync(sourcePath);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                writer.WritePropertyName(propName);
                doc.RootElement.WriteTo(writer);
                included.Add(label);
            }

            await WriteSectionAsync("catalog", catPath, "catalog");
            await WriteSectionAsync("host_links", linksPath, "intros/outros");
            await WriteSectionAsync("correlations", corrPath, "ads/stingers/news");
            await WriteSectionAsync("transcripts", transPath, "transcripts");

            writer.WriteEndObject();
            await writer.FlushAsync();

            vm.Status = $"Exported Radio Pack ({string.Join(" + ", included)}) to {dest}";
        }
        catch (Exception ex)
        {
            vm.Status = $"Could not export radio pack: {ex.Message}";
        }
    }

    private async Task ExportRadioRuleGraphAsync()
    {
        if (Vm is not { Radio.CanExportRuleGraph: true } vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Native Radio Rule Graph JSON",
            SuggestedFileName = "radio_rule_graph.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is not { } dest) return;
        await File.WriteAllTextAsync(dest, vm.Radio.ExportRuleGraphJson());
        vm.Status = $"Exported native radio rule graph to {dest}";
    }

    private async Task ExportAudioPreviewWavAsync()
    {
        if (Vm is not { } vm || vm.AudioPreview.SelectedTrack is null) return;
        var name = vm.AudioPreview.SuggestedWavName();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Audio as WAV",
            SuggestedFileName = name,
            DefaultExtension = "wav",
        });
        if (file?.TryGetLocalPath() is { } path)
            await vm.AudioPreview.ExportSelectedWavAsync(path);
    }

    private bool SelectRandomActiveItem()
    {
        if (Vm is not { } vm) return false;
        var rng = Random.Shared;

        if (vm.IsPedsMode && vm.Peds.Peds.Count > 0)
        {
            int idx = PickDifferentIndex(vm.Peds.Peds.Count, PedList.SelectedIndex, rng);
            PedList.SelectedIndex = idx;
            PedList.ScrollIntoView(vm.Peds.Peds[idx]);
            return true;
        }
        if (vm.IsModelsMode && vm.Models.Items.Count > 0)
        {
            int idx = PickDifferentIndex(vm.Models.Items.Count, ModelsList.SelectedIndex, rng);
            ModelsList.SelectedIndex = idx;
            ModelsList.ScrollIntoView(vm.Models.Items[idx]);
            return true;
        }
        if (vm.IsTexturesMode && vm.Textures.Items.Count > 0)
        {
            int idx = PickDifferentIndex(vm.Textures.Items.Count, TexturesList.SelectedIndex, rng);
            TexturesList.SelectedIndex = idx;
            TexturesList.ScrollIntoView(vm.Textures.Items[idx]);
            return true;
        }
        if (vm.IsAudioMode && vm.AudioLibrary.Items.Count > 0)
        {
            int idx = PickDifferentIndex(vm.AudioLibrary.Items.Count, AudioLibraryList.SelectedIndex, rng);
            AudioLibraryList.SelectedIndex = idx;
            AudioLibraryList.ScrollIntoView(vm.AudioLibrary.Items[idx]);
            return true;
        }
        if (vm.IsRadioMode)
        {
            if (vm.Radio.IsSongsMode && vm.Radio.Songs.Count > 0)
            {
                int idx = PickDifferentIndex(vm.Radio.Songs.Count, RadioSongList.SelectedIndex, rng);
                RadioSongList.SelectedIndex = idx;
                RadioSongList.ScrollIntoView(vm.Radio.Songs[idx]);
                return true;
            }
            if (vm.Radio.IsStationPlaylistMode && vm.Radio.StationTracks.Count > 0)
            {
                int idx = PickDifferentIndex(vm.Radio.StationTracks.Count, RadioStationTrackList.SelectedIndex, rng);
                RadioStationTrackList.SelectedIndex = idx;
                RadioStationTrackList.ScrollIntoView(vm.Radio.StationTracks[idx]);
                return true;
            }
            if (vm.Radio.Banks.Count > 0)
            {
                int idx = PickDifferentIndex(vm.Radio.Banks.Count, RadioBankList.SelectedIndex, rng);
                RadioBankList.SelectedIndex = idx;
                RadioBankList.ScrollIntoView(vm.Radio.Banks[idx]);
                return true;
            }
        }
        if (vm.IsFavoritesMode && vm.Favorites.Items.Count > 0)
        {
            int idx = PickDifferentIndex(vm.Favorites.Items.Count, FavList.SelectedIndex, rng);
            FavList.SelectedIndex = idx;
            FavList.ScrollIntoView(vm.Favorites.Items[idx]);
            return true;
        }
        if (vm.IsExplorerMode && vm.Rows.Count > 0)
        {
            var fileIndices = new System.Collections.Generic.List<int>(vm.Rows.Count);
            for (int i = 0; i < vm.Rows.Count; i++)
                if (!vm.Rows[i].IsFolder) fileIndices.Add(i);
            if (fileIndices.Count == 0) return false;
            int curPos = vm.SelectedRow is { } cur ? fileIndices.IndexOf(vm.Rows.IndexOf(cur)) : -1;
            int pick = fileIndices[PickDifferentIndex(fileIndices.Count, curPos, rng)];
            ScrollToRow(vm.Rows[pick], pick);
            return true;
        }
        return false;
    }

    private static int PickDifferentIndex(int count, int current, Random rng)
    {
        if (count <= 1) return 0;
        int next = rng.Next(count);
        if (next == current)
            next = (next + 1) % count;
        return next;
    }

    private void OnTexturePreviewWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Vm is not { Textures: { PreviewImage: { } bmp } tex } || e.Delta.Y == 0) return;
        double oldScale = _texZoomScale;
        double nextScale = Math.Clamp(oldScale * (e.Delta.Y > 0 ? 1.2 : 1.0 / 1.2), 1.0, 24.0);
        if (nextScale <= 1.02)
        {
            _texZoomScale = 1.0;
            _texPanX = 0;
            _texPanY = 0;
            ApplyTexturePreviewTransform();
            tex.PreviewZoom = null;
            e.Handled = true;
            return;
        }

        var mouse = e.GetPosition(TexturePreviewHost);
        var center = TexturePreviewImage.Bounds.Center;
        double mx = mouse.X - center.X;
        double my = mouse.Y - center.Y;
        double factor = nextScale / oldScale;
        _texPanX = mx - (mx - _texPanX) * factor;
        _texPanY = my - (my - _texPanY) * factor;
        _texZoomScale = nextScale;
        ClampTexturePreviewPan();
        ApplyTexturePreviewTransform();

        double fitScale = Math.Min(
            Math.Max(1, TexturePreviewHost.Bounds.Width - 24) / Math.Max(1, bmp.PixelSize.Width),
            Math.Max(1, TexturePreviewHost.Bounds.Height - 24) / Math.Max(1, bmp.PixelSize.Height));
        tex.PreviewZoom = fitScale * nextScale;
        e.Handled = true;
    }

    private void ClampTexturePreviewPan()
    {
        double maxX = Math.Max(0, TexturePreviewHost.Bounds.Width * (_texZoomScale - 1.0) * 0.55 + 40);
        double maxY = Math.Max(0, TexturePreviewHost.Bounds.Height * (_texZoomScale - 1.0) * 0.55 + 40);
        _texPanX = Math.Clamp(_texPanX, -maxX, maxX);
        _texPanY = Math.Clamp(_texPanY, -maxY, maxY);
    }

    private void ApplyTexturePreviewTransform()
    {
        _texScaleTransform.ScaleX = _texZoomScale;
        _texScaleTransform.ScaleY = _texZoomScale;
        _texTranslateTransform.X = _texPanX;
        _texTranslateTransform.Y = _texPanY;
    }

    private void UpdateTexturePreviewZoomedSize()
    {
        if (Vm?.Textures.PreviewZoom is null)
        {
            _texZoomScale = 1.0;
            _texPanX = 0;
            _texPanY = 0;
            ApplyTexturePreviewTransform();
        }
    }

    private async Task ExportSelectedTexturePngAsync()
    {
        if (Vm is not { Textures.CanExportPng: true } vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Texture as PNG",
            SuggestedFileName = vm.Textures.SuggestedExportFileName(),
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG Image") { Patterns = ["*.png"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
            await vm.Textures.ExportPngAsync(path);
    }

    private void OnRelationItemPointerEntered(object? sender, PointerEventArgs e)
    {
        if (Vm is not { } vm || sender is not Control { DataContext: ModelTextureRelation rel })
            return;
        vm.HoveredRelation = rel;
        _ = rel.EnsureThumbnailAsync();
        PositionRelationHoverCard(e);
    }

    private void OnRelationItemPointerMoved(object? sender, PointerEventArgs e)
    {
        if (Vm?.HoveredRelation is not null)
            PositionRelationHoverCard(e);
    }

    private void OnRelationItemPointerExited(object? sender, PointerEventArgs e)
    {
        if (Vm is { } vm && sender is Control { DataContext: ModelTextureRelation rel }
            && ReferenceEquals(vm.HoveredRelation, rel))
        {
            vm.HoveredRelation = null;
        }
    }

    private void PositionRelationHoverCard(PointerEventArgs e)
    {
        if (Vm is not { } vm) return;
        var pos = e.GetPosition(HoverOverlayCanvas);
        double cardW = vm.HoverPreviewCardWidth;
        double cardH = vm.HoverPreviewSize + 72;
        double maxW = Math.Max(cardW + 16, Bounds.Width);
        double maxH = Math.Max(cardH + 16, Bounds.Height);

        // Place cleanly to the left of the cursor so it never covers the Relations list or right edge
        double x = pos.X - cardW - 18;
        if (x < 8)
            x = Math.Min(pos.X + 18, maxW - cardW - 8);
        double y = Math.Clamp(pos.Y - cardH * 0.5, 8, maxH - cardH - 8);

        Canvas.SetLeft(RelationHoverCard, x);
        Canvas.SetTop(RelationHoverCard, y);
    }

    private async void OnExportRelationPngClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Control { DataContext: ModelTextureRelation rel } || !rel.CanExport)
            return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Referenced Texture as PNG",
            SuggestedFileName = $"{rel.Role.ToLowerInvariant()}_{rel.SafeFileStem}.png",
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG Image") { Patterns = ["*.png"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        bool ok = await vm.ModelPreview.ExportRelationPngAsync(rel, path);
        vm.Status = ok ? $"Exported texture: {path}" : "Could not decode this texture.";
    }

    private void OnOpenRelationTextureClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Control { DataContext: ModelTextureRelation { Hash: { } hash } })
            return;
        vm.Textures.FocusTextureHash(hash);
        vm.IsTexturesMode = true;
    }

    private async Task ExportAllModelRelationsPngAsync()
    {
        if (Vm is not { ModelPreview.CanExportAllRelations: true } vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Output Folder for Referenced Model Textures",
            AllowMultiple = false,
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dir) return;
        vm.Status = "Exporting model textures as PNG...";
        int exported = await vm.ModelPreview.ExportAllRelationsPngAsync(dir);
        vm.Status = exported > 0
            ? $"Exported {exported:N0} texture(s) to {dir}"
            : "No decodable textures could be exported.";
    }

    private async Task CopyAsync(Func<RowItem, string> pick)
    {
        var rows = List.SelectedItems?.OfType<RowItem>().ToList() ?? [];
        if (rows.Count == 0 || Clipboard is null) return;
        await Clipboard.SetTextAsync(string.Join(Environment.NewLine, rows.Select(pick)));
    }
}
