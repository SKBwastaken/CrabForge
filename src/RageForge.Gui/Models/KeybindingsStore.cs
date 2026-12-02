/* RAGEFORGE - Keybindings Store */

using System.IO;
using System.Text.Json;
using Avalonia.Input;

namespace RageForge.Gui.Models;

public sealed record KeybindingsConfig(
    string PrevFile = "W",
    string NextFile = "S",
    string PrevSubItem = "A",
    string NextSubItem = "D",
    string PlayPause = "Space",
    string ToggleMute = "M",
    string RandomAsset = "X");

public sealed class KeybindingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly string StorePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "keybindings.json");

    public static KeybindingsStore Shared { get; } = new();

    public event Action? Changed;

    private KeybindingsConfig _config = new();

    private KeybindingsStore() => Load();

    public KeybindingsConfig Current => _config;

    public Key PrevFile => ParseKey(_config.PrevFile, Key.W);
    public Key NextFile => ParseKey(_config.NextFile, Key.S);
    public Key PrevSubItem => ParseKey(_config.PrevSubItem, Key.A);
    public Key NextSubItem => ParseKey(_config.NextSubItem, Key.D);
    public Key PlayPause => ParseKey(_config.PlayPause, Key.Space);
    public Key ToggleMute => ParseKey(_config.ToggleMute, Key.M);
    public Key RandomAsset => ParseKey(_config.RandomAsset, Key.X);

    public void Update(KeybindingsConfig config)
    {
        _config = config;
        Save();
        Changed?.Invoke();
    }

    public void ResetDefaults() => Update(new KeybindingsConfig());

    private static Key ParseKey(string name, Key fallback) =>
        Enum.TryParse<Key>(name, ignoreCase: true, out var key) && key != Key.None ? key : fallback;

    private void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var loaded = JsonSerializer.Deserialize<KeybindingsConfig>(File.ReadAllText(StorePath));
            if (loaded is not null) _config = loaded;
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(_config, JsonOptions));
        }
        catch { }
    }
}
