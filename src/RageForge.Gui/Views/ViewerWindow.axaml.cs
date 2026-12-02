/* RAGEFORGE - Viewer Window */

using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RageForge.Gui.ViewModels;

namespace RageForge.Gui.Views;

public partial class ViewerWindow : Window
{
    private Point? _lastDrag;
    private Point? _lastImageDrag;
    private double _imageScale = 1.0;
    private double _imagePanX;
    private double _imagePanY;
    private readonly Avalonia.Media.ScaleTransform _imageScaleTransform = new(1, 1);
    private readonly Avalonia.Media.TranslateTransform _imageTranslateTransform = new(0, 0);
    private bool _isScrubbingVideo;

    public ViewerWindow()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (Gpu.FirstPersonMode) return;
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind == PointerUpdateKind.XButton1Pressed)
            {
                Vm?.NavigateBy(-1);
                e.Handled = true;
            }
            else if (kind == PointerUpdateKind.XButton2Pressed)
            {
                Vm?.NavigateBy(1);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        ExportButton.Click += async (_, _) => await ExportAsync();
        FavoriteButton.Click += async (_, _) => await EditFavoriteAsync();
        ResetViewButton.Click += (_, _) =>
        {
            Gpu.ResetView(clearSaved: true);
            Vm?.ResetView();
            if (Vm is { } vm) vm.Status = "Reset 3D camera to default.";
        };
        LockCameraCheck.IsCheckedChanged += (_, _) => Gpu.LockCamera = LockCameraCheck.IsChecked == true;
        WireframeCheck.IsCheckedChanged += (_, _) => Gpu.Wireframe = WireframeCheck.IsChecked == true;
        Gpu.SceneLost += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => Vm?.ReloadScene());
        Gpu.InitFailed += () => { if (Vm is { } vm) vm.UseSoftware = true; };
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName is nameof(PreviewViewModel.Image) or nameof(PreviewViewModel.ImageZoom))
                    UpdateZoomedImageSize();
                if (e.PropertyName is nameof(PreviewViewModel.VideoPosition) or nameof(PreviewViewModel.VideoDuration) && !_isScrubbingVideo)
                    UpdateVideoTimelineVisual();
                if (e.PropertyName != nameof(PreviewViewModel.IsModel) || !vm.IsModel) return;
                await Task.Delay(2000);
                if (!Gpu.IsReady)
                    vm.UseSoftware = true;
            };
        };
        TrackList.DoubleTapped += (_, _) => Vm?.PlayAudioCommand.Execute(null);

        ZoomedImage.RenderTransform = new Avalonia.Media.TransformGroup
        {
            Children = { _imageScaleTransform, _imageTranslateTransform },
        };
        ImageHost.AddHandler(PointerWheelChangedEvent, OnImageWheel, RoutingStrategies.Tunnel);
        ImageHost.PointerPressed += (_, e) =>
        {
            if (Vm is not { IsImageZoomed: true } || !e.GetCurrentPoint(ImageHost).Properties.IsLeftButtonPressed) return;
            _lastImageDrag = e.GetPosition(ImageHost);
            e.Pointer.Capture(ImageHost);
        };
        ImageHost.PointerReleased += (_, e) =>
        {
            _lastImageDrag = null;
            if (e.Pointer.Captured == ImageHost)
                e.Pointer.Capture(null);
        };
        ImageHost.PointerMoved += (_, e) =>
        {
            if (_lastImageDrag is not { } last || Vm is not { IsImageZoomed: true }) return;
            var p = e.GetPosition(ImageHost);
            var delta = p - last;
            _imagePanX += delta.X;
            _imagePanY += delta.Y;
            ClampViewerImagePan();
            ApplyViewerImageTransform();
            _lastImageDrag = p;
        };
        ImageHost.DoubleTapped += (_, _) => Vm?.ResetImageZoom();
        VideoTrackHit.SizeChanged += (_, _) => UpdateVideoTimelineVisual();
        VideoTrackHit.PointerPressed += (_, e) =>
        {
            if (Vm is not { IsVideo: true } vm || !e.GetCurrentPoint(VideoTrackHit).Properties.IsLeftButtonPressed) return;
            _isScrubbingVideo = true;
            vm.PauseVideo();
            e.Pointer.Capture(VideoTrackHit);
            ScrubToPointer(e);
            e.Handled = true;
        };
        VideoTrackHit.PointerMoved += (_, e) =>
        {
            if (!_isScrubbingVideo || Vm is not { IsVideo: true }) return;
            ScrubToPointer(e);
            e.Handled = true;
        };
        VideoTrackHit.PointerReleased += async (_, e) =>
        {
            if (!_isScrubbingVideo) return;
            _isScrubbingVideo = false;
            if (e.Pointer.Captured == VideoTrackHit)
                e.Pointer.Capture(null);
            if (Vm is { IsVideo: true } vm && VideoTrackHit.Bounds.Width > 1)
            {
                double ratio = Math.Clamp(e.GetPosition(VideoTrackHit).X / VideoTrackHit.Bounds.Width, 0, 1);
                UpdateVideoTimelineByRatio(ratio);
                await vm.SeekVideoAsync(ratio * vm.VideoDuration);
            }
            e.Handled = true;
        };

        Viewport.PointerPressed += (_, e) =>
        {
            _lastDrag = e.GetPosition(Viewport);
            e.Pointer.Capture(Viewport);
        };
        Viewport.PointerReleased += (_, e) =>
        {
            _lastDrag = null;
            e.Pointer.Capture(null);
        };
        Viewport.PointerMoved += (_, e) =>
        {
            if (_lastDrag is not { } last || Vm is not { } vm) return;
            var p = e.GetPosition(Viewport);
            vm.Rotate((float)(p.X - last.X) * 0.01f, (float)(p.Y - last.Y) * 0.01f);
            _lastDrag = p;
        };
        Viewport.PointerWheelChanged += (_, e) => Vm?.Zoom(e.Delta.Y > 0 ? 1.15f : 1f / 1.15f);
        Viewport.DoubleTapped += (_, _) => Vm?.ResetView();
        Viewport.SizeChanged += (_, e) =>
            Vm?.SetViewport((int)(e.NewSize.Width * RenderScaling), (int)(e.NewSize.Height * RenderScaling));

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Closed += (_, _) => Vm?.Dispose();
    }

    private PreviewViewModel? Vm => DataContext as PreviewViewModel;

    private async void OnCycleMeshTextureClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button { Tag: MeshLayerItem item }) return;
        await vm.CycleMeshTextureAsync(item);
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Gpu.FirstPersonMode)
            {
                Gpu.FirstPersonMode = false;
                if (Vm is { } escVm) escVm.Status = "First-Person camera off.";
                e.Handled = true;
                return;
            }
            Close();
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox { IsReadOnly: false }
            && Vm is { } fvm && (fvm.IsModel || fvm.Scene is not null))
        {
            Gpu.FirstPersonMode = !Gpu.FirstPersonMode;
            if (Gpu.FirstPersonMode)
            {
                Gpu.Focus();
                fvm.Status = "First-Person camera ON (WASD move · Space/Ctrl up/down · Shift faster · Wheel speed · F/Esc exit)";
            }
            else
            {
                fvm.Status = "First-Person camera off.";
            }
            e.Handled = true;
            return;
        }
        if (Gpu.FirstPersonMode)
            return;
        if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await ExportAsync();
            return;
        }
        if (e.Key == Key.D && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Vm is { CanFavorite: true })
        {
            e.Handled = true;
            await EditFavoriteAsync();
            return;
        }
        if ((e.Key == Key.F2 || (e.Key == Key.R && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox { IsReadOnly: false }))
            && Vm is { CanFavorite: true })
        {
            e.Handled = true;
            await RenameCurrentAsync();
            return;
        }
        if (Vm is not { } vm || e.Source is TextBox { IsReadOnly: false }) return;

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            var kb = RageForge.Gui.Models.KeybindingsStore.Shared;
            if (e.Key == kb.ToggleMute && vm.IsAudioOrVideo)
            {
                vm.ToggleMute();
                e.Handled = true;
                return;
            }
            if (e.Key == kb.PlayPause)
            {
                if (vm.IsVideo)
                {
                    vm.PlayVideoCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
                if (vm.IsAudio)
                {
                    vm.ToggleAudioPlayStop();
                    e.Handled = true;
                    return;
                }
            }
            if (vm.Scene is null && !Gpu.FirstPersonMode)
            {
                if (e.Key == kb.RandomAsset)
                {
                    vm.NavigateRandom();
                    e.Handled = true;
                    return;
                }
                bool hasSubList = (vm.IsImage && vm.HasDictionary) || (vm.IsAudio && vm.Tracks.Count > 0);
                if (e.Key == kb.PrevFile || e.Key == Key.Up)
                {
                    if (hasSubList)
                    {
                        vm.StepSubItem(-1);
                        ScrollActiveSubItemIntoView(vm);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == kb.PrevFile || vm.IsLoading || vm.IsModel || vm.IsVideo || vm.IsImage)
                    {
                        vm.NavigateBy(-1);
                        e.Handled = true;
                        return;
                    }
                }
                if (e.Key == kb.NextFile || e.Key == Key.Down)
                {
                    if (hasSubList)
                    {
                        vm.StepSubItem(1);
                        ScrollActiveSubItemIntoView(vm);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == kb.NextFile || vm.IsLoading || vm.IsModel || vm.IsVideo || vm.IsImage)
                    {
                        vm.NavigateBy(1);
                        e.Handled = true;
                        return;
                    }
                }
                if (e.Key == kb.PrevSubItem || e.Key == Key.Left || e.Key == Key.PageUp)
                {
                    vm.NavigateBy(-1);
                    e.Handled = true;
                    return;
                }
                if (e.Key == kb.NextSubItem || e.Key == Key.Right || e.Key == Key.PageDown)
                {
                    vm.NavigateBy(1);
                    e.Handled = true;
                    return;
                }
            }
        }

        switch (e.Key)
        {
            case Key.Left or Key.PageUp:
                vm.NavigateBy(-1);
                e.Handled = true;
                break;
            case Key.Right or Key.PageDown:
                vm.NavigateBy(1);
                e.Handled = true;
                break;
            case Key.Up or Key.Down when vm.IsLoading || vm.IsModel || vm.IsVideo || (vm.IsImage && !vm.HasDictionary):
                vm.NavigateBy(e.Key == Key.Up ? -1 : 1);
                e.Handled = true;
                break;
        }
    }

    private void ScrollActiveSubItemIntoView(PreviewViewModel vm)
    {
        if (vm.IsImage && vm.SelectedDictTexture is { } dt)
            DictList.ScrollIntoView(dt);
        else if (vm.IsAudio && vm.SelectedTrack is { } tr)
            TrackList.ScrollIntoView(tr);
    }

    private void OnImageWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Vm is not { IsImage: true, Image: { } bmp } vm || e.Delta.Y == 0) return;
        double oldScale = _imageScale;
        double nextScale = Math.Clamp(oldScale * (e.Delta.Y > 0 ? 1.2 : 1.0 / 1.2), 1.0, 24.0);
        if (nextScale <= 1.02)
        {
            _imageScale = 1.0;
            _imagePanX = 0;
            _imagePanY = 0;
            ApplyViewerImageTransform();
            vm.ImageZoom = null;
            e.Handled = true;
            return;
        }

        var mouse = e.GetPosition(ImageHost);
        var center = ZoomedImage.Bounds.Center;
        double mx = mouse.X - center.X;
        double my = mouse.Y - center.Y;
        double factor = nextScale / oldScale;
        _imagePanX = mx - (mx - _imagePanX) * factor;
        _imagePanY = my - (my - _imagePanY) * factor;
        _imageScale = nextScale;
        ClampViewerImagePan();
        ApplyViewerImageTransform();

        double fitScale = Math.Min(1.0, Math.Min(
            Math.Max(1, ImageHost.Bounds.Width - 24) / Math.Max(1, bmp.PixelSize.Width),
            Math.Max(1, ImageHost.Bounds.Height - 24) / Math.Max(1, bmp.PixelSize.Height)));
        vm.ImageZoom = fitScale * nextScale;
        e.Handled = true;
    }

    private void ClampViewerImagePan()
    {
        double maxX = Math.Max(0, ImageHost.Bounds.Width * (_imageScale - 1.0) * 0.55 + 40);
        double maxY = Math.Max(0, ImageHost.Bounds.Height * (_imageScale - 1.0) * 0.55 + 40);
        _imagePanX = Math.Clamp(_imagePanX, -maxX, maxX);
        _imagePanY = Math.Clamp(_imagePanY, -maxY, maxY);
    }

    private void ApplyViewerImageTransform()
    {
        _imageScaleTransform.ScaleX = _imageScale;
        _imageScaleTransform.ScaleY = _imageScale;
        _imageTranslateTransform.X = _imagePanX;
        _imageTranslateTransform.Y = _imagePanY;
    }

    private void UpdateZoomedImageSize()
    {
        if (Vm?.ImageZoom is null)
        {
            _imageScale = 1.0;
            _imagePanX = 0;
            _imagePanY = 0;
            ApplyViewerImageTransform();
        }
    }

    private void ScrubToPointer(PointerEventArgs e)
    {
        if (Vm is not { IsVideo: true } vm || VideoTrackHit.Bounds.Width <= 1) return;
        double ratio = Math.Clamp(e.GetPosition(VideoTrackHit).X / VideoTrackHit.Bounds.Width, 0, 1);
        UpdateVideoTimelineByRatio(ratio);
        vm.PreviewScrubFrame(ratio * vm.VideoDuration);
    }

    private void UpdateVideoTimelineVisual()
    {
        if (Vm is not { VideoDuration: > 0 } vm) return;
        double ratio = Math.Clamp(vm.VideoPosition / vm.VideoDuration, 0, 1);
        UpdateVideoTimelineByRatio(ratio);
    }

    private void UpdateVideoTimelineByRatio(double ratio)
    {
        double w = Math.Max(0, VideoTrackHit.Bounds.Width);
        double x = ratio * w;
        VideoTrackFill.Width = x;
        VideoTrackThumb.Margin = new Thickness(x - 6, 0, 0, 0);
    }

    private async Task RenameCurrentAsync()
    {
        if (Vm is not { CanFavorite: true } vm) return;
        var dlg = FavoriteDialog.ForRename(vm.FavoriteLabel, vm.CurrentOriginalName, vm.HasCustomLabel);
        var res = await dlg.ShowDialog<FavoriteDialogResult?>(this);
        if (res is null) return;
        if (res.Action == FavoriteDialogAction.Save)
            vm.SetCustomLabel(res.Label);
        else if (res.Action == FavoriteDialogAction.Remove)
            vm.SetCustomLabel(null);
    }

    private async Task EditFavoriteAsync()
    {
        if (Vm is not { CanFavorite: true } vm) return;
        var dlg = new FavoriteDialog(vm.FavoriteLabel, vm.CurrentOriginalName, vm.IsFavorite);
        var res = await dlg.ShowDialog<FavoriteDialogResult?>(this);
        if (res is null) return;
        if (res.Action == FavoriteDialogAction.Save)
            vm.SetFavorite(res.Label);
        else if (res.Action == FavoriteDialogAction.Remove)
            vm.RemoveFavorite();
    }

    private async Task ExportAsync()
    {
        if (Vm is not { } vm) return;
        var name = vm.SuggestedExportName();
        var options = new FilePickerSaveOptions
        {
            Title = "Export",
            SuggestedFileName = name,
            DefaultExtension = Path.GetExtension(name).TrimStart('.'),
        };
        if (vm.IsVideo)
        {
            options.FileTypeChoices =
            [
                new FilePickerFileType("MP4 Video") { Patterns = ["*.mp4"] },
                new FilePickerFileType("QuickTime Movie") { Patterns = ["*.mov"] },
                new FilePickerFileType("Bink 2 Raw") { Patterns = ["*.bk2"] },
            ];
        }
        var file = await StorageProvider.SaveFilePickerAsync(options);
        if (file?.TryGetLocalPath() is { } path)
            await vm.ExportAsync(path);
    }
}
