/* CRABFORGE - Optional user-supplied radio catalog loader */

using System.IO;
using RageForge.Core.Audio;

namespace RageForge.Gui.Models;

public static class RadioCatalogStore
{
    private static RadioCatalogData? _cached;
    private static bool _loaded;

    public static event Action? Changed;

    public static string UserCatalogPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "radio_catalog.json");

    public static RadioCatalogData? Get()
    {
        if (!_loaded)
        {
            _cached = LoadCore(null);
            _loaded = true;
        }
        return _cached;
    }

    public static RadioCatalogData? Reload(string? gameRoot = null)
    {
        _cached = LoadCore(gameRoot);
        _loaded = true;
        Changed?.Invoke();
        return _cached;
    }

    public static RadioCatalogData? ImportFromFile(string sourcePath)
    {
        var parsed = RadioCatalogData.TryLoad(sourcePath);
        if (parsed is null)
            return null;
        string dest = UserCatalogPath;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourcePath, dest, overwrite: true);
        _cached = parsed;
        _loaded = true;
        Changed?.Invoke();
        return parsed;
    }

    private static RadioCatalogData? LoadCore(string? gameRoot)
    {
        var candidates = new List<string>
        {
            UserCatalogPath,
            Path.Combine(AppContext.BaseDirectory, "radio_catalog.json"),
        };
        if (!string.IsNullOrWhiteSpace(gameRoot))
            candidates.Add(Path.Combine(gameRoot, "radio_catalog.json"));

        foreach (var path in candidates)
        {
            try
            {
                if (File.Exists(path))
                    return RadioCatalogData.TryLoad(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }
}
