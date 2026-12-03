using RageForge.Core.Model;
using RageForge.Core.Peds;
using RageForge.Core.Ttpf;
using Xunit;

namespace RageForge.Core.Tests;

public sealed class PedFabricBakerTests
{
    private static DecodedTexture MakeMask(int w, int h, byte r = 128, byte g = 180, byte b = 128)
    {
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = 255;
        }
        return new DecodedTexture { Rgba = rgba, Width = (uint)w, Height = (uint)h, Mip = 0, Key = 1 };
    }

    [Fact]
    public void Bake_WhenDisabled_MatchesLegacyGrayscaleCloth()
    {
        var mask = MakeMask(8, 8, r: 90, g: 160, b: 200);
        var legacy = PedAssembler.Cloth(mask, 42);
        var baked = PedFabricBaker.Bake(mask, null, new PedFabricOptions(Enabled: false), 42);

        Assert.Equal(legacy.Rgba, baked.Rgba);
    }

    [Fact]
    public void Bake_WithPresetTintAndDenim_ProducesColoredVariedFabric()
    {
        var mask = MakeMask(16, 16, r: 128, g: 190, b: 128);
        var baked = PedFabricBaker.Bake(
            mask,
            null,
            new PedFabricOptions(Enabled: true, TintPreset: "Denim Blue", Style: PedFabricStyle.Denim),
            99);

        // Blue channel should clearly exceed red channel for Denim Blue
        Assert.True(baked.Rgba[2] > baked.Rgba[0] + 15);
        // Weave should create subtle pixel-to-pixel variation
        var distinctBlues = Enumerable.Range(0, 16 * 16).Select(i => baked.Rgba[i * 4 + 2]).Distinct().Count();
        Assert.True(distinctBlues > 2);
    }

    [Fact]
    public void Bake_WithEmbeddedPalette_SamplesPaletteColor()
    {
        var palRgba = new byte[64 * 4];
        for (int i = 0; i < 64; i++)
        {
            palRgba[i * 4] = 220;     // R
            palRgba[i * 4 + 1] = 40;  // G
            palRgba[i * 4 + 2] = 50;  // B
            palRgba[i * 4 + 3] = 255;
        }
        var palette = TintPalette.FromRgba(palRgba);
        var mask = MakeMask(8, 8, g: 128);
        var baked = PedFabricBaker.Bake(
            mask,
            palette,
            new PedFabricOptions(Enabled: true, TintPreset: "Auto", Style: PedFabricStyle.Flat),
            77);

        Assert.Equal(220, baked.Rgba[0]);
        Assert.Equal(40, baked.Rgba[1]);
        Assert.Equal(50, baked.Rgba[2]);
    }
}
