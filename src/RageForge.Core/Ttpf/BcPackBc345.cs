/* RAGEFORGE - BCPack BC3 / BC4 / BC5 */
/* Codec constants and BC3/BC4/BC5 block reconstruction derived from MIT-licensed reference tables (see THIRD_PARTY_NOTICES.md). */

using System.Buffers.Binary;
using System.Text.Json;

namespace RageForge.Core.Ttpf;

internal static class BcPackBc345
{
    public static ReadOnlySpan<byte> Bc3AlphabetBits => [3, 3, 7, 5, 5, 5, 5, 4, 5, 4, 7, 7];
    public static ReadOnlySpan<byte> Bc4AlphabetBits => [7, 7, 7, 7, 5, 5, 5, 5, 5, 5, 5, 5];
    public static ReadOnlySpan<byte> Bc5AlphabetBits => [3, 3, 7, 7, 5, 5, 5, 5, 5, 5, 5, 5];

    private static readonly int[][] Quadrants =
    [
        [0, 1, 4, 5],
        [2, 3, 6, 7],
        [8, 9, 12, 13],
        [10, 11, 14, 15],
    ];

    private static readonly byte[] PosCodes3 = [0, 2, 3, 4, 5, 6, 7, 1];
    private static readonly byte[] CodePos3 = [0, 7, 1, 2, 3, 4, 5, 6];
    private static readonly byte[] PosCodes2 = [0, 2, 3, 1];
    private static readonly byte[] CodePos2 = [0, 3, 1, 2];

    private sealed class Tables
    {
        public required int[] Pairs3 { get; init; }
        public required int[] Pairs4 { get; init; }
        public required int[] Pairs5 { get; init; }
        public required int[] Quads { get; init; }
        public required int[]?[] History3 { get; init; }
        public required int[]?[] History4 { get; init; }
        public required int[]?[] History5 { get; init; }

        public int[] Pairs(int codec) => codec switch { 3 => Pairs3, 4 => Pairs4, _ => Pairs5 };
        public int[]?[] History(int codec) => codec switch { 3 => History3, 4 => History4, _ => History5 };
    }

    private static readonly Lazy<Tables> LoadedTables = new(LoadTables);

    private static Tables LoadTables()
    {
        using var stream = typeof(BcPackBc345).Assembly.GetManifestResourceStream("RageForge.Core.Ttpf.Bc345.json")
            ?? throw new InvalidOperationException("Missing embedded resource RageForge.Core.Ttpf.Bc345.json.");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var pairs = root.GetProperty("pairs");
        var history = root.GetProperty("history");

        return new Tables
        {
            Pairs3 = ReadNullableIntArray(pairs.GetProperty("3"), 64),
            Pairs4 = ReadNullableIntArray(pairs.GetProperty("4"), 64),
            Pairs5 = ReadNullableIntArray(pairs.GetProperty("5"), 64),
            Quads = ReadNullableIntArray(root.GetProperty("quads"), 256),
            History3 = ReadHistory(history.GetProperty("3")),
            History4 = ReadHistory(history.GetProperty("4")),
            History5 = ReadHistory(history.GetProperty("5")),
        };
    }

    private static int[] ReadNullableIntArray(JsonElement arr, int expectedLen)
    {
        var result = new int[expectedLen];
        Array.Fill(result, -1);
        int i = 0;
        foreach (var el in arr.EnumerateArray())
        {
            if (i >= expectedLen) break;
            result[i] = el.ValueKind == JsonValueKind.Number ? el.GetInt32() : -1;
            i++;
        }
        return result;
    }

    private static int[]?[] ReadHistory(JsonElement arr)
    {
        var result = new int[256][];
        int i = 0;
        foreach (var el in arr.EnumerateArray())
        {
            if (i >= 256) break;
            if (el.ValueKind == JsonValueKind.Array)
            {
                var row = new int[el.GetArrayLength()];
                int k = 0;
                foreach (var v in el.EnumerateArray())
                    row[k++] = v.GetInt32();
                result[i] = row;
            }
            i++;
        }
        return result;
    }

    public static byte[]? Decode(ReadOnlySpan<byte> data, int codecMode, int virtualLength)
    {
        int blockBytes = codecMode == 4 ? 8 : 16;
        int elemsPerBlock = codecMode == 4 ? 1 : 2;
        if (virtualLength < blockBytes || virtualLength % blockBytes != 0)
            return null;
        int blocks = virtualLength / blockBytes;
        if (blocks > (1 << 20))
            return null;

        ReadOnlySpan<byte> bits = codecMode switch
        {
            3 => Bc3AlphabetBits,
            4 => Bc4AlphabetBits,
            5 => Bc5AlphabetBits,
            _ => default,
        };
        if (bits.IsEmpty)
            return null;

        var lanes = BcPack.DecodeLanes(data, bits, blocks * elemsPerBlock);
        if (lanes is null)
            return null;

        return Assemble(lanes, codecMode, blocks);
    }

    internal static byte[]? Assemble(ushort[][] lanes, int codecMode, int blocks)
    {
        var tables = LoadedTables.Value;
        var pairsTable = tables.Pairs(codecMode);
        var quadsTable = tables.Quads;
        var historyTable = tables.History(codecMode);

        int epCount = codecMode switch { 4 => 2, 5 => 4, _ => 8 };
        ReadOnlySpan<int> zero = codecMode switch
        {
            4 => [128, 128],
            5 => [128, 128, 128, 128],
            _ => [128, 128, 0, 0, 0, 0, 0, 0],
        };
        ReadOnlySpan<int> mods = codecMode switch
        {
            4 => [256, 256],
            5 => [256, 256, 256, 256],
            _ => [256, 256, 32, 64, 32, 32, 64, 32],
        };

        var endpointsRing = new int[256][];
        var words0Ring = new ulong[256];
        var words1Ring = new ulong[256];
        var colourRing = new uint[256];

        int blockBytes = codecMode == 4 ? 8 : 16;
        var output = new byte[blocks * blockBytes];
        Span<int> deltas = stackalloc int[8];

        for (int i = 0; i < blocks; i++)
        {
            int indexRef = ReferenceSymbol(lanes, codecMode, i, 1);
            if (indexRef > i)
                return null;

            int ref0 = ReferenceSymbol(lanes, codecMode, i, 0);
            int d = ((indexRef + BcPack.Signed((ushort)ref0)) % 256 + 256) % 256;

            ReadOnlySpan<int> predictor;
            if (d == 0)
            {
                predictor = zero;
            }
            else if (d <= i)
            {
                predictor = endpointsRing[(i - d) & 255];
            }
            else
            {
                int slot = 256 + i - d;
                var hist = historyTable[slot];
                if (hist is null || hist.Length < epCount)
                    return null;
                predictor = hist;
            }

            FillResiduals(lanes, codecMode, i, deltas);
            var ep = new int[epCount];
            for (int k = 0; k < epCount; k++)
            {
                int m = mods[k];
                int v = (predictor[k] + deltas[k]) % m;
                if (v < 0) v += m;
                ep[k] = v;
            }
            endpointsRing[i & 255] = ep;

            ulong w0 = 0, w1 = 0;
            uint colour = 0;
            if (codecMode == 4)
            {
                for (int p = 0; p < 8; p++)
                {
                    int rank = lanes[4 + p][i];
                    if ((uint)rank >= 64u || pairsTable[rank] < 0) return null;
                    w0 |= (ulong)(uint)pairsTable[rank] << (6 * p);
                }
            }
            else if (codecMode == 5)
            {
                for (int ch = 0; ch < 2; ch++)
                {
                    ulong w = 0;
                    for (int p = 0; p < 8; p++)
                    {
                        int lane = 4 + 4 * ch + (p >> 1);
                        int rank = lanes[lane][2 * i + (p & 1)];
                        if ((uint)rank >= 64u || pairsTable[rank] < 0) return null;
                        w |= (ulong)(uint)pairsTable[rank] << (6 * p);
                    }
                    if (ch == 0) w0 = w; else w1 = w;
                }
            }
            else // BC3
            {
                for (int p = 0; p < 8; p++)
                {
                    int lane = 3 + (p >> 1);
                    int rank = lanes[lane][2 * i + (p & 1)];
                    if ((uint)rank >= 64u || pairsTable[rank] < 0) return null;
                    w0 |= (ulong)(uint)pairsTable[rank] << (6 * p);
                }
                for (int q = 0; q < 4; q++)
                {
                    int lane = 10 + (q >> 1);
                    int rank = lanes[lane][2 * i + (q & 1)];
                    if ((uint)rank >= 256u || quadsTable[rank] < 0) return null;
                    int pattern = quadsTable[rank];
                    var pixels = Quadrants[q];
                    for (int k = 0; k < 4; k++)
                        colour |= (uint)((pattern >> (2 * k)) & 3) << (2 * pixels[k]);
                }
            }

            if (indexRef != 0)
            {
                int prev = (i - indexRef) & 255;
                w0 = AddIndexPositions48(w0, words0Ring[prev]);
                if (codecMode == 5)
                    w1 = AddIndexPositions48(w1, words1Ring[prev]);
                else if (codecMode == 3)
                    colour = AddIndexPositions32(colour, colourRing[prev]);
            }

            words0Ring[i & 255] = w0;
            words1Ring[i & 255] = w1;
            colourRing[i & 255] = colour;

            var dst = output.AsSpan(i * blockBytes, blockBytes);
            dst[0] = (byte)ep[0];
            dst[1] = (byte)ep[1];
            WriteU48LittleEndian(dst[2..], w0);

            if (codecMode == 5)
            {
                dst[8] = (byte)ep[2];
                dst[9] = (byte)ep[3];
                WriteU48LittleEndian(dst[10..], w1);
            }
            else if (codecMode == 3)
            {
                ushort c0 = (ushort)((ep[2] << 11) | (ep[3] << 5) | ep[4]);
                ushort c1 = (ushort)((ep[5] << 11) | (ep[6] << 5) | ep[7]);
                BinaryPrimitives.WriteUInt16LittleEndian(dst[8..], c0);
                BinaryPrimitives.WriteUInt16LittleEndian(dst[10..], c1);
                BinaryPrimitives.WriteUInt32LittleEndian(dst[12..], colour);
            }
        }

        return output;
    }

    internal static ulong AddIndexPositions48(ulong residual, ulong predictor)
    {
        ulong word = 0;
        for (int shift = 0; shift < 48; shift += 3)
        {
            int v = (CodePos3[(int)((residual >> shift) & 7)] + CodePos3[(int)((predictor >> shift) & 7)]) & 7;
            word |= (ulong)PosCodes3[v] << shift;
        }
        return word;
    }

    internal static uint AddIndexPositions32(uint residual, uint predictor)
    {
        uint word = 0;
        for (int shift = 0; shift < 32; shift += 2)
        {
            int v = (CodePos2[(int)((residual >> shift) & 3)] + CodePos2[(int)((predictor >> shift) & 3)]) & 3;
            word |= (uint)PosCodes2[v] << shift;
        }
        return word;
    }

    private static int ReferenceSymbol(ushort[][] lanes, int codecMode, int block, int lane)
    {
        if (codecMode == 4)
            return lanes[lane][block];
        int a = lanes[lane][2 * block];
        int b = lanes[lane][2 * block + 1];
        int res = 0;
        for (int k = 0; k < 4; k++)
            res |= (((a >> k) & 1) << (2 * k)) | (((b >> k) & 1) << (2 * k + 1));
        return res;
    }

    private static void FillResiduals(ushort[][] lanes, int codecMode, int block, Span<int> dst)
    {
        if (codecMode == 4)
        {
            dst[0] = BcPack.Signed(lanes[2][block]);
            dst[1] = BcPack.Signed(lanes[3][block]);
        }
        else if (codecMode == 5)
        {
            dst[0] = BcPack.Signed(lanes[2][2 * block]);
            dst[1] = BcPack.Signed(lanes[2][2 * block + 1]);
            dst[2] = BcPack.Signed(lanes[3][2 * block]);
            dst[3] = BcPack.Signed(lanes[3][2 * block + 1]);
        }
        else
        {
            dst[0] = BcPack.Signed(lanes[2][2 * block]);
            dst[1] = BcPack.Signed(lanes[2][2 * block + 1]);
            dst[2] = BcPack.Signed(lanes[7][2 * block]);
            dst[3] = BcPack.Signed(lanes[8][2 * block]);
            dst[4] = BcPack.Signed(lanes[9][2 * block]);
            dst[5] = BcPack.Signed(lanes[7][2 * block + 1]);
            dst[6] = BcPack.Signed(lanes[8][2 * block + 1]);
            dst[7] = BcPack.Signed(lanes[9][2 * block + 1]);
        }
    }

    private static void WriteU48LittleEndian(Span<byte> dst, ulong value)
    {
        for (int i = 0; i < 6; i++)
            dst[i] = (byte)((value >> (8 * i)) & 0xFF);
    }
}
