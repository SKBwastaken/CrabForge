/* RAGEFORGE - Explorer Column Layout Persistence */

using System.IO;
using System.Text.Json;

namespace RageForge.Gui.Models;

public sealed class ColumnLayout
{
    public bool AutoFit { get; set; }
    public bool ShowNumber { get; set; } = true;
    public bool ShowType { get; set; } = true;
    public bool ShowSize { get; set; } = true;
    public bool ShowLocation { get; set; } = true;
    public double NumberWidth { get; set; } = 48;
    public double NameWidth { get; set; } = 340;
    public double TypeWidth { get; set; } = 140;
    public double SizeWidth { get; set; } = 85;
    public double LocationWidth { get; set; } = 180;

    public bool RadioAutoFit { get; set; }
    public bool RadioShowNumber { get; set; } = true;
    public bool RadioShowTitle { get; set; } = true;
    public bool RadioShowArtist { get; set; } = true;
    public bool RadioShowKind { get; set; } = true;
    public bool RadioShowDuration { get; set; } = true;
    public bool RadioShowSize { get; set; } = true;
    public bool RadioShowArchive { get; set; } = true;
    public double RadioNumberWidth { get; set; } = 40;
    public double RadioTitleWidth { get; set; } = 280;
    public double RadioArtistWidth { get; set; } = 170;
    public double RadioKindWidth { get; set; } = 68;
    public double RadioDurationWidth { get; set; } = 70;
    public double RadioSizeWidth { get; set; } = 82;
    public double RadioArchiveWidth { get; set; } = 155;

    public bool FavoritesAutoFit { get; set; }
    public bool FavoritesShowName { get; set; } = true;
    public bool FavoritesShowType { get; set; } = true;
    public bool FavoritesShowSize { get; set; } = true;
    public bool FavoritesShowLocation { get; set; } = true;
    public double FavoritesNameWidth { get; set; } = 320;
    public double FavoritesTypeWidth { get; set; } = 140;
    public double FavoritesSizeWidth { get; set; } = 85;
    public double FavoritesLocationWidth { get; set; } = 200;

    public bool ModelsShowType { get; set; } = true;
    public bool ModelsShowSize { get; set; } = true;
    public bool ModelsShowArchive { get; set; } = true;
    public double ModelsNameWidth { get; set; } = 240;
    public double ModelsTypeWidth { get; set; } = 110;
    public double ModelsSizeWidth { get; set; } = 82;
    public double ModelsArchiveWidth { get; set; } = 155;

    public bool TexturesShowFormat { get; set; } = true;
    public bool TexturesShowSize { get; set; } = true;
    public bool TexturesShowLocation { get; set; } = true;
    public double TexturesNameWidth { get; set; } = 230;
    public double TexturesFormatWidth { get; set; } = 175;
    public double TexturesSizeWidth { get; set; } = 82;
    public double TexturesLocationWidth { get; set; } = 155;
    public double TexturesPreviewWidth { get; set; } = 360;

    public bool AudioShowGroup { get; set; } = true;
    public bool AudioShowTracks { get; set; } = true;
    public bool AudioShowLength { get; set; } = true;
    public bool AudioShowFormat { get; set; } = true;
    public bool AudioShowSize { get; set; } = true;
    public bool AudioShowArchive { get; set; } = true;
    public double AudioNameWidth { get; set; } = 260;
    public double AudioGroupWidth { get; set; } = 145;
    public double AudioTracksWidth { get; set; } = 56;
    public double AudioLengthWidth { get; set; } = 64;
    public double AudioFormatWidth { get; set; } = 135;
    public double AudioSizeWidth { get; set; } = 82;
    public double AudioArchiveWidth { get; set; } = 160;

    public bool RadioBankShowType { get; set; } = true;
    public bool RadioBankShowTracks { get; set; } = true;
    public bool RadioBankShowLength { get; set; } = true;
    public bool RadioBankShowSize { get; set; } = true;
    public bool RadioBankShowArchive { get; set; } = true;
    public double RadioBankNameWidth { get; set; } = 260;
    public double RadioBankTypeWidth { get; set; } = 115;
    public double RadioBankTracksWidth { get; set; } = 58;
    public double RadioBankLengthWidth { get; set; } = 64;
    public double RadioBankSizeWidth { get; set; } = 82;
    public double RadioBankArchiveWidth { get; set; } = 155;

    public bool RadioSongShowArtist { get; set; } = true;
    public bool RadioSongShowDuration { get; set; } = true;
    public bool RadioSongShowSize { get; set; } = true;
    public bool RadioSongShowArchive { get; set; } = true;
    public double RadioSongNameWidth { get; set; } = 260;
    public double RadioSongArtistWidth { get; set; } = 170;
    public double RadioSongDurationWidth { get; set; } = 70;
    public double RadioSongSizeWidth { get; set; } = 82;
    public double RadioSongArchiveWidth { get; set; } = 155;
}

public static class ColumnLayoutStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RageForge",
        "columns.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static ColumnLayout Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<ColumnLayout>(File.ReadAllText(FilePath));
                if (loaded is not null)
                {
                    loaded.NumberWidth = Math.Clamp(loaded.NumberWidth, 32, 160);
                    loaded.NameWidth = Math.Clamp(loaded.NameWidth, 80, 1400);
                    loaded.TypeWidth = Math.Clamp(loaded.TypeWidth, 50, 800);
                    loaded.SizeWidth = Math.Clamp(loaded.SizeWidth, 50, 400);
                    loaded.LocationWidth = Math.Clamp(loaded.LocationWidth, 60, 1200);
                    loaded.RadioNumberWidth = Math.Clamp(loaded.RadioNumberWidth, 32, 160);
                    loaded.RadioTitleWidth = Math.Clamp(loaded.RadioTitleWidth, 80, 1400);
                    loaded.RadioArtistWidth = Math.Clamp(loaded.RadioArtistWidth, 60, 1000);
                    loaded.RadioKindWidth = Math.Clamp(loaded.RadioKindWidth, 50, 400);
                    loaded.RadioDurationWidth = Math.Clamp(loaded.RadioDurationWidth, 50, 260);
                    loaded.RadioSizeWidth = Math.Clamp(loaded.RadioSizeWidth, 50, 300);
                    loaded.RadioArchiveWidth = Math.Clamp(loaded.RadioArchiveWidth, 60, 1000);
                    loaded.FavoritesNameWidth = Math.Clamp(loaded.FavoritesNameWidth, 80, 1400);
                    loaded.FavoritesTypeWidth = Math.Clamp(loaded.FavoritesTypeWidth, 50, 800);
                    loaded.FavoritesSizeWidth = Math.Clamp(loaded.FavoritesSizeWidth, 50, 400);
                    loaded.FavoritesLocationWidth = Math.Clamp(loaded.FavoritesLocationWidth, 60, 1200);
                    loaded.ModelsNameWidth = Math.Clamp(loaded.ModelsNameWidth, 80, 1400);
                    loaded.ModelsTypeWidth = Math.Clamp(loaded.ModelsTypeWidth, 50, 800);
                    loaded.ModelsSizeWidth = Math.Clamp(loaded.ModelsSizeWidth, 50, 400);
                    loaded.ModelsArchiveWidth = Math.Clamp(loaded.ModelsArchiveWidth, 60, 1000);
                    loaded.TexturesNameWidth = Math.Clamp(loaded.TexturesNameWidth, 80, 1400);
                    loaded.TexturesFormatWidth = Math.Clamp(loaded.TexturesFormatWidth, 70, 800);
                    loaded.TexturesSizeWidth = Math.Clamp(loaded.TexturesSizeWidth, 50, 400);
                    loaded.TexturesLocationWidth = Math.Clamp(loaded.TexturesLocationWidth, 60, 1000);
                    loaded.TexturesPreviewWidth = Math.Clamp(loaded.TexturesPreviewWidth, 240, 900);
                    loaded.AudioNameWidth = Math.Clamp(loaded.AudioNameWidth, 80, 1400);
                    loaded.AudioGroupWidth = Math.Clamp(loaded.AudioGroupWidth, 60, 600);
                    loaded.AudioTracksWidth = Math.Clamp(loaded.AudioTracksWidth, 44, 200);
                    loaded.AudioLengthWidth = Math.Clamp(loaded.AudioLengthWidth, 50, 220);
                    loaded.AudioFormatWidth = Math.Clamp(loaded.AudioFormatWidth, 60, 600);
                    loaded.AudioSizeWidth = Math.Clamp(loaded.AudioSizeWidth, 50, 300);
                    loaded.AudioArchiveWidth = Math.Clamp(loaded.AudioArchiveWidth, 60, 1000);
                    loaded.RadioBankNameWidth = Math.Clamp(loaded.RadioBankNameWidth, 80, 1400);
                    loaded.RadioBankTypeWidth = Math.Clamp(loaded.RadioBankTypeWidth, 55, 500);
                    loaded.RadioBankTracksWidth = Math.Clamp(loaded.RadioBankTracksWidth, 44, 200);
                    loaded.RadioBankLengthWidth = Math.Clamp(loaded.RadioBankLengthWidth, 50, 220);
                    loaded.RadioBankSizeWidth = Math.Clamp(loaded.RadioBankSizeWidth, 50, 300);
                    loaded.RadioBankArchiveWidth = Math.Clamp(loaded.RadioBankArchiveWidth, 60, 1000);
                    loaded.RadioSongNameWidth = Math.Clamp(loaded.RadioSongNameWidth, 80, 1400);
                    loaded.RadioSongArtistWidth = Math.Clamp(loaded.RadioSongArtistWidth, 60, 1000);
                    loaded.RadioSongDurationWidth = Math.Clamp(loaded.RadioSongDurationWidth, 50, 260);
                    loaded.RadioSongSizeWidth = Math.Clamp(loaded.RadioSongSizeWidth, 50, 300);
                    loaded.RadioSongArchiveWidth = Math.Clamp(loaded.RadioSongArchiveWidth, 60, 1000);
                    return loaded;
                }
            }
        }
        catch
        {
        }
        return new ColumnLayout();
    }

    public static void Save(ColumnLayout layout)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(layout, JsonOpts));
        }
        catch
        {
        }
    }
}
