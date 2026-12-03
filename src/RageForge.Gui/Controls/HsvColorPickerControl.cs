/* RAGEFORGE - Full-Spectrum HSV Color Picker Control */

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace RageForge.Gui.Controls;

public sealed class HsvColorPickerControl : Control
{
    private const double HueBarHeight = 14;
    private const double Gap = 10;

    private double _hue = 217;
    private double _sat = 0.76;
    private double _val = 0.96;
    private bool _draggingSv;
    private bool _draggingHue;

    public event Action<Color>? ColorChanged;
    public event Action<Color>? ColorCommitted;

    public Color SelectedColor
    {
        get => HsvToColor(_hue, _sat, _val);
        set
        {
            ColorToHsv(value, out _hue, out _sat, out _val);
            InvalidateVisual();
        }
    }

    public HsvColorPickerControl()
    {
        MinHeight = 152;
        MinWidth = 200;
        ClipToBounds = false;
    }

    private Rect SvRect => new(0, 0, Math.Max(1, Bounds.Width), Math.Max(1, Bounds.Height - HueBarHeight - Gap));
    private Rect HueRect => new(0, Math.Max(0, Bounds.Height - HueBarHeight), Math.Max(1, Bounds.Width), HueBarHeight);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var sv = SvRect;
        var hue = HueRect;

        // 1. Saturation / Value square
        var baseHueColor = HsvToColor(_hue, 1.0, 1.0);
        var radius = new CornerRadius(6);

        context.DrawRectangle(new SolidColorBrush(baseHueColor), null, sv, 6, 6);

        var whiteGrad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Colors.White, 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            ],
        };
        context.DrawRectangle(whiteGrad, null, sv, 6, 6);

        var blackGrad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                new GradientStop(Colors.Black, 1),
            ],
        };
        context.DrawRectangle(blackGrad, null, sv, 6, 6);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 1), sv, 6, 6);

        // SV thumb
        double svX = sv.X + Math.Clamp(_sat, 0, 1) * sv.Width;
        double svY = sv.Y + (1.0 - Math.Clamp(_val, 0, 1)) * sv.Height;
        context.DrawEllipse(new SolidColorBrush(SelectedColor), new Pen(Brushes.Black, 3), new Point(svX, svY), 7, 7);
        context.DrawEllipse(null, new Pen(Brushes.White, 2), new Point(svX, svY), 7, 7);

        // 2. Rainbow Hue bar
        var rainbow = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#FF0000"), 0.000),
                new GradientStop(Color.Parse("#FFFF00"), 0.167),
                new GradientStop(Color.Parse("#00FF00"), 0.333),
                new GradientStop(Color.Parse("#00FFFF"), 0.500),
                new GradientStop(Color.Parse("#0000FF"), 0.667),
                new GradientStop(Color.Parse("#FF00FF"), 0.833),
                new GradientStop(Color.Parse("#FF0000"), 1.000),
            ],
        };
        double hr = HueBarHeight / 2.0;
        context.DrawRectangle(rainbow, null, hue, hr, hr);

        // Hue thumb
        double hueX = hue.X + Math.Clamp(_hue / 360.0, 0, 1) * hue.Width;
        double hueY = hue.Y + hue.Height / 2.0;
        context.DrawEllipse(new SolidColorBrush(baseHueColor), new Pen(Brushes.Black, 2.5), new Point(hueX, hueY), 7.5, 7.5);
        context.DrawEllipse(null, new Pen(Brushes.White, 2), new Point(hueX, hueY), 7.5, 7.5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pt = e.GetPosition(this);
        if (pt.Y >= HueRect.Y - 4)
        {
            _draggingHue = true;
            _draggingSv = false;
            UpdateHueFromPoint(pt);
        }
        else
        {
            _draggingSv = true;
            _draggingHue = false;
            UpdateSvFromPoint(pt);
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_draggingSv && !_draggingHue) return;
        var pt = e.GetPosition(this);
        if (_draggingSv) UpdateSvFromPoint(pt);
        else if (_draggingHue) UpdateHueFromPoint(pt);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_draggingSv && !_draggingHue) return;
        _draggingSv = false;
        _draggingHue = false;
        e.Pointer.Capture(null);
        ColorCommitted?.Invoke(SelectedColor);
        e.Handled = true;
    }

    private void UpdateSvFromPoint(Point pt)
    {
        var sv = SvRect;
        _sat = Math.Clamp((pt.X - sv.X) / sv.Width, 0, 1);
        _val = Math.Clamp(1.0 - (pt.Y - sv.Y) / sv.Height, 0, 1);
        InvalidateVisual();
        ColorChanged?.Invoke(SelectedColor);
    }

    private void UpdateHueFromPoint(Point pt)
    {
        var hue = HueRect;
        _hue = Math.Clamp((pt.X - hue.X) / hue.Width, 0, 1) * 359.99;
        InvalidateVisual();
        ColorChanged?.Invoke(SelectedColor);
    }

    private static Color HsvToColor(double h, double s, double v)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb(
            (byte)Math.Round(Math.Clamp((r + m) * 255.0, 0, 255)),
            (byte)Math.Round(Math.Clamp((g + m) * 255.0, 0, 255)),
            (byte)Math.Round(Math.Clamp((b + m) * 255.0, 0, 255)));
    }

    private static void ColorToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        v = max;
        s = max <= 1e-6 ? 0 : delta / max;

        if (delta <= 1e-6)
        {
            h = 0;
            return;
        }

        if (Math.Abs(max - r) < 1e-6)
            h = 60.0 * (((g - b) / delta) % 6.0);
        else if (Math.Abs(max - g) < 1e-6)
            h = 60.0 * (((b - r) / delta) + 2.0);
        else
            h = 60.0 * (((r - g) / delta) + 4.0);

        if (h < 0) h += 360.0;
    }
}
