using RageForge.Core.Ttpf;
using Xunit;

namespace RageForge.Core.Tests;

public sealed class BcPackBc345Tests
{
    [Fact]
    public void AddIndexPositions48_ZeroPredictor_IsIdentity()
    {
        ulong sample = 0x1234_5678_9ABCul;
        Assert.Equal(sample, BcPackBc345.AddIndexPositions48(sample, 0));
    }

    [Fact]
    public void AddIndexPositions32_ZeroPredictor_IsIdentity()
    {
        uint sample = 0xE41B_93C0u;
        Assert.Equal(sample, BcPackBc345.AddIndexPositions32(sample, 0));
    }

    [Fact]
    public void Assemble_Bc4ZeroLanes_ProducesValid8ByteBlockWithDefaultEndpoints()
    {
        var lanes = new ushort[12][];
        for (int i = 0; i < 12; i++)
            lanes[i] = [0];

        var block = BcPackBc345.Assemble(lanes, codecMode: 4, blocks: 1);
        Assert.NotNull(block);
        Assert.Equal(8, block.Length);
        Assert.Equal(128, block[0]);
        Assert.Equal(128, block[1]);
    }

    [Fact]
    public void Assemble_Bc5ZeroLanes_ProducesValid16ByteDualChannelBlock()
    {
        var lanes = new ushort[12][];
        for (int i = 0; i < 12; i++)
            lanes[i] = [0, 0];

        var block = BcPackBc345.Assemble(lanes, codecMode: 5, blocks: 1);
        Assert.NotNull(block);
        Assert.Equal(16, block.Length);
        Assert.Equal(128, block[0]);
        Assert.Equal(128, block[1]);
        Assert.Equal(128, block[8]);
        Assert.Equal(128, block[9]);
    }

    [Fact]
    public void Assemble_Bc3ZeroLanes_ProducesValid16ByteBlock()
    {
        var lanes = new ushort[12][];
        for (int i = 0; i < 12; i++)
            lanes[i] = [0, 0];

        var block = BcPackBc345.Assemble(lanes, codecMode: 3, blocks: 1);
        Assert.NotNull(block);
        Assert.Equal(16, block.Length);
        Assert.Equal(128, block[0]);
        Assert.Equal(128, block[1]);
    }

    [Fact]
    public void Decode_RejectsInvalidVirtualLength()
    {
        Assert.Null(BcPack.DecodeBc3([0, 1, 2], 7));
        Assert.Null(BcPack.DecodeBc4([0, 1, 2], 7));
        Assert.Null(BcPack.DecodeBc5([0, 1, 2], 15));
    }
}
