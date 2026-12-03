using System.Buffers.Binary;
using System.Text;
using RageForge.Core.Hashing;
using RageForge.Core.Metadata;
using Xunit;

namespace RageForge.Core.Tests;

public sealed class PsinDocumentTests
{
    [Fact]
    public void TryParse_DecodesSyntheticBigEndianPsinToXmlJsonAndSchema()
    {
        uint rootType = Joaat.Hash("TestConfig");
        uint fEnabled = Joaat.Hash("enabled");
        uint fCount = Joaat.Hash("count");
        uint fScale = Joaat.Hash("scale");
        uint fLabel = Joaat.Hash("label");

        // Build PSIN data payload (16 bytes: bool + pad + int32 + float + hash)
        var dataBody = new byte[16];
        dataBody[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(dataBody.AsSpan(4), 42);
        BinaryPrimitives.WriteInt32BigEndian(dataBody.AsSpan(8), BitConverter.SingleToInt32Bits(2.5f));
        BinaryPrimitives.WriteUInt32BigEndian(dataBody.AsSpan(12), Joaat.Hash("TestConfig"));

        // Build PSCH schema body: count=1, index(hash, off=8+4+8=20), struct(kind=0, flags=0, fields=4, size=16) + 4*16 bytes
        var pschBody = new byte[4 + 8 + 12 + 4 * 16];
        BinaryPrimitives.WriteUInt32BigEndian(pschBody.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt32BigEndian(pschBody.AsSpan(4), rootType);
        BinaryPrimitives.WriteUInt32BigEndian(pschBody.AsSpan(8), 8 + 12); // offset relative to section start
        pschBody[12] = 0; // struct
        BinaryPrimitives.WriteUInt16BigEndian(pschBody.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32BigEndian(pschBody.AsSpan(20), 16);
        WriteFieldBe(pschBody.AsSpan(24 + 0 * 16), fEnabled, 0x00, 0, 0);
        WriteFieldBe(pschBody.AsSpan(24 + 1 * 16), fCount, 0x05, 4, 0);
        WriteFieldBe(pschBody.AsSpan(24 + 2 * 16), fScale, 0x07, 8, 0);
        WriteFieldBe(pschBody.AsSpan(24 + 3 * 16), fLabel, 0x0B, 12, 0);

        // Build PMAP body: rootId=1, count=1, block(rootType, offset=0, len=16)
        var pmapBody = new byte[8 + 12];
        BinaryPrimitives.WriteUInt32BigEndian(pmapBody.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt32BigEndian(pmapBody.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(pmapBody.AsSpan(8), rootType);
        BinaryPrimitives.WriteUInt32BigEndian(pmapBody.AsSpan(12), 0);
        BinaryPrimitives.WriteUInt32BigEndian(pmapBody.AsSpan(16), 16);

        // Build STRF string pool
        var strBody = Encoding.ASCII.GetBytes("TestConfig\0enabled\0count\0scale\0label\0");

        using var ms = new MemoryStream();
        WriteSectionBe(ms, "PSIN", dataBody);
        WriteSectionBe(ms, "PSCH", pschBody);
        WriteSectionBe(ms, "PMAP", pmapBody);
        WriteSectionBe(ms, "STRF", strBody);

        var doc = PsinDocument.TryParse(ms.ToArray());
        Assert.NotNull(doc);
        Assert.True(doc.IsBigEndian);
        Assert.Equal(4, doc.Sections.Count);
        Assert.Single(doc.Structs);
        Assert.Single(doc.DataBlocks);
        Assert.NotNull(doc.Root);

        string xml = PsinFormatters.ToXml(doc);
        Assert.Contains("type=\"TestConfig\"", xml);
        Assert.Contains("<enabled type=\"bool\">true</enabled>", xml);
        Assert.Contains("<count type=\"int32\">42</count>", xml);
        Assert.Contains("<scale type=\"float\">2.5</scale>", xml);
        Assert.Contains("<label type=\"hash\">TestConfig</label>", xml);

        string json = PsinFormatters.ToJson(doc);
        Assert.Contains("\"enabled\": \"true\"", json);
        Assert.Contains("\"count\": \"42\"", json);

        string schema = PsinFormatters.ToSchemaSummary(doc);
        Assert.Contains("struct TestConfig (size=16, fields=4)", schema);
    }

    [Fact]
    public void TryParse_RejectsNonPsinAndTruncatedBuffersSafely()
    {
        Assert.Null(PsinDocument.TryParse([]));
        Assert.Null(PsinDocument.TryParse("NOPE1234"u8));
        Assert.Null(PsinDocument.TryParse("PSIN\xFF\xFF\xFF\xFF"u8));
    }

    private static void WriteSectionBe(Stream s, string tag, byte[] body)
    {
        Span<byte> hdr = stackalloc byte[8];
        Encoding.ASCII.GetBytes(tag, hdr[..4]);
        BinaryPrimitives.WriteUInt32BigEndian(hdr[4..], (uint)(8 + body.Length));
        s.Write(hdr);
        s.Write(body);
    }

    private static void WriteFieldBe(Span<byte> dst, uint hash, byte type, int offset, uint refKey)
    {
        BinaryPrimitives.WriteUInt32BigEndian(dst[..4], hash);
        dst[4] = type;
        BinaryPrimitives.WriteUInt32BigEndian(dst[8..12], (uint)offset);
        BinaryPrimitives.WriteUInt32BigEndian(dst[12..16], refKey);
    }
}
