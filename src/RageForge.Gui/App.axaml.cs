/* RAGEFORGE - App */

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RageForge.Gui.ViewModels;
using RageForge.Gui.Views;

namespace RageForge.Gui;

public partial class App : Application
{
    public const string DefaultAccentHex = "#3B82F6";
    public const string GamingAccentKey = "GAMING";

    private static Avalonia.Threading.DispatcherTimer? _gamingTimer;
    private static Avalonia.Media.SolidColorBrush? _gamingBrush;
    private static double _gamingHue;

    private static string AccentPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "accent.txt");

    private static string BackgroundPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "background.txt");

    public static string LoadSavedAccentHex()
    {
        try
        {
            if (File.Exists(AccentPath))
            {
                string raw = File.ReadAllText(AccentPath).Trim();
                if (raw.Equals(GamingAccentKey, StringComparison.OrdinalIgnoreCase))
                    return GamingAccentKey;
                if (Avalonia.Media.Color.TryParse(raw, out _))
                    return raw.ToUpperInvariant();
            }
        }
        catch (IOException)
        {
        }
        return DefaultAccentHex;
    }

    public static void ApplyAccentColor(string hex, bool persist = true)
    {
        string normalized = hex.Trim().ToUpperInvariant();
        if (normalized == GamingAccentKey)
        {
            StartGamingRgb();
        }
        else
        {
            StopGamingRgb();
            if (!Avalonia.Media.Color.TryParse(normalized, out var color))
                return;
            SetAccentBrush(new Avalonia.Media.SolidColorBrush(color));
        }

        if (persist)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AccentPath)!);
                File.WriteAllText(AccentPath, normalized);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void SetAccentBrush(Avalonia.Media.SolidColorBrush brush)
    {
        if (Current?.Resources is not { } res) return;
        res["RfAccent"] = brush;
        foreach (var dict in res.ThemeDictionaries.Values)
        {
            if (dict is Avalonia.Controls.ResourceDictionary rd && rd.ContainsKey("RfAccent"))
                rd["RfAccent"] = brush;
        }
    }

    private static void StartGamingRgb()
    {
        _gamingBrush ??= new Avalonia.Media.SolidColorBrush(HsvToColor(_gamingHue, 0.82, 0.96));
        SetAccentBrush(_gamingBrush);
        if (_gamingTimer is null)
        {
            _gamingTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _gamingTimer.Tick += (_, _) =>
            {
                _gamingHue = (_gamingHue + 1.2) % 360.0;
                if (_gamingBrush is not null)
                    _gamingBrush.Color = HsvToColor(_gamingHue, 0.82, 0.96);
            };
        }
        _gamingTimer.Start();
    }

    private static void StopGamingRgb() => _gamingTimer?.Stop();

    private static Avalonia.Media.Color HsvToColor(double h, double s, double v)
    {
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
        return Avalonia.Media.Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    public static string? LoadSavedBackgroundHex()
    {
        try
        {
            if (File.Exists(BackgroundPath))
            {
                var raw = File.ReadAllText(BackgroundPath).Trim();
                if (raw.Length > 0 && Avalonia.Media.Color.TryParse(raw, out _))
                    return raw;
            }
        }
        catch (IOException)
        {
        }
        return null;
    }

    public static void ApplyBackgroundColor(string? hex, bool persist = true)
    {
        if (Current?.Resources is not { } res) return;

        if (string.IsNullOrWhiteSpace(hex) || !Avalonia.Media.Color.TryParse(hex.Trim(), out var baseColor))
        {
            RestoreDefaultBackgroundBrushes(res);
            if (persist)
            {
                try
                {
                    if (File.Exists(BackgroundPath))
                        File.Delete(BackgroundPath);
                }
                catch (IOException) { }
            }
            return;
        }

        double luma = 0.2126 * baseColor.R + 0.7152 * baseColor.G + 0.0722 * baseColor.B;
        bool isDarkBase = luma < 128;

        var surface = new Avalonia.Media.SolidColorBrush(baseColor);
        var chrome = new Avalonia.Media.SolidColorBrush(ShiftColor(baseColor, isDarkBase ? 8 : -11));
        var card = new Avalonia.Media.SolidColorBrush(ShiftColor(baseColor, isDarkBase ? 13 : -6));
        var border = new Avalonia.Media.SolidColorBrush(ShiftColor(baseColor, isDarkBase ? 28 : -30));
        var bg = new Avalonia.Media.SolidColorBrush(ShiftColor(baseColor, isDarkBase ? -6 : -4));

        res["RfSurface"] = surface;
        res["RfChrome"] = chrome;
        res["RfCard"] = card;
        res["RfBorder"] = border;
        res["RfBg"] = bg;

        foreach (var dict in res.ThemeDictionaries.Values)
        {
            if (dict is Avalonia.Controls.ResourceDictionary rd)
            {
                rd["RfSurface"] = surface;
                rd["RfChrome"] = chrome;
                rd["RfCard"] = card;
                rd["RfBorder"] = border;
                rd["RfBg"] = bg;
            }
        }

        if (persist)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BackgroundPath)!);
                File.WriteAllText(BackgroundPath, $"#{baseColor.R:X2}{baseColor.G:X2}{baseColor.B:X2}");
            }
            catch (IOException) { }
        }
    }

    private static void RestoreDefaultBackgroundBrushes(Avalonia.Controls.IResourceDictionary res)
    {
        res.Remove("RfSurface");
        res.Remove("RfChrome");
        res.Remove("RfCard");
        res.Remove("RfBorder");
        res.Remove("RfBg");

        foreach (var (key, dict) in res.ThemeDictionaries)
        {
            if (dict is not Avalonia.Controls.ResourceDictionary rd) continue;
            bool isDark = string.Equals(key?.ToString(), "Dark", StringComparison.OrdinalIgnoreCase);
            if (isDark)
            {
                rd["RfChrome"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#202022"));
                rd["RfSurface"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#18181A"));
                rd["RfCard"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#232326"));
                rd["RfBorder"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333338"));
                rd.Remove("RfBg");
            }
            else
            {
                rd["RfChrome"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F3F3F3"));
                rd["RfSurface"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FFFFFF"));
                rd["RfCard"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F8F8F9"));
                rd["RfBorder"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#D9D9D9"));
                rd.Remove("RfBg");
            }
        }
    }

    private static Avalonia.Media.Color ShiftColor(Avalonia.Media.Color c, int delta) =>
        Avalonia.Media.Color.FromRgb(
            (byte)Math.Clamp(c.R + delta, 0, 255),
            (byte)Math.Clamp(c.G + delta, 0, 255),
            (byte)Math.Clamp(c.B + delta, 0, 255));

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ApplyAccentColor(LoadSavedAccentHex(), persist: false);
        var savedBg = LoadSavedBackgroundHex();
        if (!string.IsNullOrWhiteSpace(savedBg))
            ApplyBackgroundColor(savedBg, persist: false);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            CrashLog.Install();
            LegacyFiles.Clean();
            var vm = new MainViewModel();
            CrashLog.Report = message => Avalonia.Threading.Dispatcher.UIThread.Post(() => vm.Status = message);
            var window = new MainWindow { DataContext = vm };
            var splash = new SplashWindow();
            var args = desktop.Args ?? [];
            int at = Array.IndexOf(args, "--open");
            string? open = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;

            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = splash;

            splash.Opened += async (_, _) =>
            {
                await vm.InitializeAsync(allowPrompts: false);
                desktop.MainWindow = window;
                desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
                window.Show();
                splash.Close();
            };

            window.Opened += (_, _) =>
            {
                vm.RaiseStartupPromptsIfNeeded();
                if (open is not null)
                    vm.OpenByName(open);
                int t = Array.IndexOf(args, "--time");
                if (t >= 0 && t + 1 < args.Length && double.TryParse(args[t + 1], System.Globalization.CultureInfo.InvariantCulture, out var hours))
                    vm.World.TimeOfDay = Math.Clamp(hours, 0, 23.99);
                int w = Array.IndexOf(args, "--world");
                if (w >= 0 && w + 1 < args.Length)
                    vm.OpenWorldByName(args[w + 1]);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3000);
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(vm.CheckForUpdateAsync);
                });
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}