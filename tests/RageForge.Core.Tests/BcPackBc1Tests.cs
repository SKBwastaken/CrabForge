using System.Buffers.Binary;
using RageForge.Core.Ttpf;

namespace RageForge.Core.Tests;

public sealed class BcPackBc1Tests
{
    [Fact]
    public void AssembleBc1_canonicalizes_inverted_four_color_block_with_code3()
    {
        var lanes = new ushort[12][];
        for (int i = 0; i < 12; i++)
            lanes[i] = new ushort[1];

        // c0 = (4, 8, 4) < c1 = (24, 48, 24) via even ZigZag deltas (2 * v)
        lanes[0][0] = 0; // d = 0 (pred = 0)
        lanes[2][0] = 8;  // r0 = 4
        lanes[3][0] = 16; // g0 = 8
        lanes[4][0] = 8;  // b0 = 4
        lanes[5][0] = 48; // r1 = 24
        lanes[6][0] = 96; // g1 = 48
        lanes[7][0] = 48; // b1 = 24

        // Quadrant table with code 3 present in quadrant 0
        var qbits = new uint[4 * 256];
        qbits[0] = 0x00000003u; // pixel 0 has code 3

        var window = new byte[256 * 6];
        var raw = BcPack.AssembleBc1(lanes, window, qbits);

        ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0, 2));
        ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(2, 2));
        uint idx = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4));

        Assert.True(c0 > c1);
        Assert.Equal(0x00000003u ^ 0x55555555u, idx);
    }

    [Fact]
    public void AssembleBc1_preserves_three_color_block_without_code3()
    {
        var lanes = new ushort[12][];
        for (int i = 0; i < 12; i++)
            lanes[i] = new ushort[1];

        lanes[0][0] = 0;
        lanes[2][0] = 8;  // r0 = 4
        lanes[3][0] = 16; // g0 = 8
        lanes[4][0] = 8;  // b0 = 4
        lanes[5][0] = 48; // r1 = 24
        lanes[6][0] = 96; // g1 = 48
        lanes[7][0] = 48; // b1 = 24

        // Only codes 0, 1, 2 (no code 3)
        var qbits = new uint[4 * 256];
        qbits[0] = 0x00000002u;

        var window = new byte[256 * 6];
        var raw = BcPack.AssembleBc1(lanes, window, qbits);

        ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0, 2));
        ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(2, 2));
        uint idx = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4));

        Assert.True(c0 < c1);
        Assert.Equal(0x00000002u, idx);
    }
}
