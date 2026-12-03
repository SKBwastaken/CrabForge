/* RAGEFORGE - Ped Tinting & Procedural Fabric Baker */

using RageForge.Core.Model;
using RageForge.Core.Ttpf;

namespace RageForge.Core.Peds;

public enum PedFabricStyle
{
    Auto,
    Cotton,
    Denim,
    Leather,
    Knit,
    Nylon,
    Flat,
}

public sealed record PedFabricOptions(
    bool Enabled = true,
    string TintPreset = "Auto",
    PedFabricStyle Style = PedFabricStyle.Auto,
    float DetailStrength = 0.22f,
    int TileFrequency = 24)
{
    public static PedFabricOptions Default { get; } = new();
}

public static class PedFabricBaker
{
    private const int ClothFloor = 48;
    private const float ClothRange = 0.62f;

    public static IReadOnlyList<string> TintPresets { get; } =
    [
        "Auto",
        "Denim Blue",
        "Navy",
        "Charcoal",
        "Olive",
        "Crimson",
        "Cream",
        "Sand",
        "Burgundy",
        "Forest",
        "Slate",
        "Grayscale",
    ];

    public static IReadOnlyList<PedFabricStyle> FabricStyles { get; } =
    [
        PedFabricStyle.Auto,
        PedFabricStyle.Cotton,
        PedFabricStyle.Denim,
        PedFabricStyle.Leather,
        PedFabricStyle.Knit,
        PedFabricStyle.Nylon,
        PedFabricStyle.Flat,
    ];

    public static (byte R, byte G, byte B) ResolvePresetColor(string preset, string? pieceName) => preset switch
    {
        "Denim Blue" => (64, 96, 142),
        "Navy" => (46, 62, 94),
        "Charcoal" => (58, 60, 66),
        "Olive" => (92, 102, 72),
        "Crimson" => (152, 52, 56),
        "Cream" => (212, 202, 184),
        "Sand" => (178, 158, 126),
        "Burgundy" => (116, 46, 60),
        "Forest" => (52, 92, 68),
        "Slate" => (98, 114, 130),
        "Grayscale" => (168, 168, 168),
        _ => InferColorFromPieceName(pieceName),
    };

    public static PedFabricStyle ResolveStyle(PedFabricStyle style, string? pieceName)
    {
        if (style != PedFabricStyle.Auto)
            return style;
        if (string.IsNullOrWhiteSpace(pieceName))
            return PedFabricStyle.Cotton;
        var n = pieceName.ToLowerInvariant();
        if (n.Contains("jean") || n.Contains("denim")) return PedFabricStyle.Denim;
        if (n.Contains("leather") || n.Contains("boot") || n.Contains("shoe") || n.Contains("heel") || n.Contains("belt")) return PedFabricStyle.Leather;
        if (n.Contains("sweater") || n.Contains("knit") || n.Contains("cardigan") || n.Contains("hoodie")) return PedFabricStyle.Knit;
        if (n.Contains("jacket") || n.Contains("coat") || n.Contains("parka") || n.Contains("rain") || n.Contains("swim")) return PedFabricStyle.Nylon;
        return PedFabricStyle.Cotton;
    }

    private static (byte R, byte G, byte B) InferColorFromPieceName(string? pieceName)
    {
        if (string.IsNullOrWhiteSpace(pieceName))
            return (116, 126, 140);
        var n = pieceName.ToLowerInvariant();
        if (n.Contains("jean") || n.Contains("denim")) return (64, 96, 142);
        if (n.Contains("boot") || n.Contains("shoe") || n.Contains("heel") || n.Contains("sneaker")) return (60, 58, 62);
        if (n.Contains("jacket") || n.Contains("coat") || n.Contains("blazer")) return (64, 70, 82);
        if (n.Contains("pants") || n.Contains("chino") || n.Contains("short") || n.Contains("trouser")) return (148, 134, 112);
        if (n.Contains("shirt") || n.Contains("tshirt") || n.Contains("top") || n.Contains("blouse") || n.Contains("tank")) return (192, 186, 174);
        if (n.Contains("dress") || n.Contains("skirt") || n.Contains("gown")) return (136, 68, 82);
        if (n.Contains("hoodie") || n.Contains("sweater")) return (84, 98, 84);
        // Stable pleasant fallback color per piece name hash
        uint h = 2166136261u;
        foreach (char c in n) h = (h ^ c) * 16777619u;
        return (h % 6) switch
        {
            0 => (72, 98, 136),
            1 => (146, 134, 116),
            2 => (92, 104, 84),
            3 => (126, 76, 82),
            4 => (78, 84, 94),
            _ => (176, 168, 154),
        };
    }

    public static DecodedTexture Bake(
        DecodedTexture mask,
        TintPalette? embeddedPalette,
        PedFabricOptions options,
        ulong key,
        string? pieceName = null)
    {
        if (!options.Enabled)
            return PedAssembler.Cloth(mask, key);

        int w = (int)mask.Width;
        int h = (int)mask.Height;
        var rgba = new byte[mask.Rgba.Length];
        var style = ResolveStyle(options.Style, pieceName);
        var (baseR, baseG, baseB) = ResolvePresetColor(options.TintPreset, pieceName);
        bool usePalette = embeddedPalette is not null && options.TintPreset == "Auto" && embeddedPalette.RowLength >= 16;
        int paletteRow = usePalette ? Math.Min(1, embeddedPalette!.Rows - 1) : 0;
        float strength = Math.Clamp(options.DetailStrength, 0f, 0.5f);
        int freq = Math.Clamp(options.TileFrequency, 4, 96);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int o = 4 * (y * w + x);
                byte rMask = mask.Rgba[o];
                byte gShade = mask.Rgba[o + 1];
                byte bZone = mask.Rgba[o + 2];

                float shade = Math.Clamp((ClothFloor + gShade * ClothRange) / 255f, 0.08f, 1.0f);
                float tr, tg, tb;
                if (usePalette)
                {
                    int idx = Math.Clamp(2 + (gShade * Math.Min(53, embeddedPalette!.RowLength - 3)) / 255, 0, embeddedPalette.RowLength - 1);
                    uint col = embeddedPalette.Colour(paletteRow, idx);
                    tr = col & 0xFF;
                    tg = (col >> 8) & 0xFF;
                    tb = (col >> 16) & 0xFF;
                }
                else
                {
                    // Subtle warm/cool secondary zone shift from R/B mask channels
                    float zoneShift = ((bZone - 128) / 255f) * 0.14f + ((rMask - 128) / 255f) * 0.08f;
                    float mul = Math.Clamp(shade * (1.18f + zoneShift), 0.12f, 1.35f);
                    tr = baseR * mul;
                    tg = baseG * mul;
                    tb = baseB * mul;
                }

                float weave = style == PedFabricStyle.Flat ? 0f : SampleWeave(style, x, y, freq);
                float grain = 1f + weave * strength;

                rgba[o] = (byte)Math.Clamp(tr * grain, 0f, 255f);
                rgba[o + 1] = (byte)Math.Clamp(tg * grain, 0f, 255f);
                rgba[o + 2] = (byte)Math.Clamp(tb * grain, 0f, 255f);
                rgba[o + 3] = 255;
            }
        }

        return new DecodedTexture
        {
            Rgba = rgba,
            Width = mask.Width,
            Height = mask.Height,
            Mip = 0,
            Key = key,
        };
    }

    private static float SampleWeave(PedFabricStyle style, int x, int y, int freq)
    {
        float u = (x * freq) * 0.06283185f; // 2*pi/100 scale
        float v = (y * freq) * 0.06283185f;
        return style switch
        {
            PedFabricStyle.Denim => MathF.Sin(u + v * 2f) * 0.55f + MathF.Sin(u * 2f - v) * 0.25f,
            PedFabricStyle.Leather => HashNoise(x / 2, y / 2) * 0.6f + MathF.Sin(u * 0.5f) * MathF.Cos(v * 0.5f) * 0.25f,
            PedFabricStyle.Knit => MathF.Sin(u * 1.6f) * 0.5f + MathF.Sin(v * 0.8f + MathF.Sin(u) * 0.6f) * 0.4f,
            PedFabricStyle.Nylon => ((x & 3) == 0 || (y & 3) == 0) ? 0.35f : -0.12f,
            _ => (MathF.Sin(u) * MathF.Cos(v)) * 0.65f, // Cotton plain weave
        };
    }

    private static float HashNoise(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFF) / 32767.5f - 1f;
        }
    }
}
