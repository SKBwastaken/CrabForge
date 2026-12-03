/* RAGEFORGE - Clean-Room PSIN (PSO) Metadata Container Parser */

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using RageForge.Core.Hashing;

namespace RageForge.Core.Metadata;

public sealed record PsinSection(string Tag, int Offset, int Length, bool BigEndian);

public sealed record PsinFieldDef(uint NameHash, byte Type, byte SubType, ushort Flags, int Offset, uint ReferenceKey);

public sealed record PsinStructDef(uint NameHash, int Size, ushort Flags, IReadOnlyList<PsinFieldDef> Fields);

public sealed record PsinEnumValue(uint NameHash, int Value);

public sealed record PsinEnumDef(uint NameHash, IReadOnlyList<PsinEnumValue> Values);

public sealed record PsinDataBlock(int Index, uint TypeHash, int Offset, int Length);

public abstract record PsinNode;

public sealed record PsinScalarNode(string TypeName, string Value, uint? RawHash = null) : PsinNode;

public sealed record PsinObjectNode(uint TypeHash, int BlockIndex, int Offset, IReadOnlyList<(uint FieldHash, string TypeName, PsinNode Value)> Fields) : PsinNode;

public sealed record PsinArrayNode(string ElementType, IReadOnlyList<PsinNode> Items, int TotalCount) : PsinNode;

public sealed class PsinDocument
{
    private const int MaxDepth = 12;
    private const int MaxArrayItems = 512;
    private const int MaxNodes = 16_384;

    public bool IsBigEndian { get; init; }
    public int TotalBytes { get; init; }
    public IReadOnlyList<PsinSection> Sections { get; init; } = [];
    public IReadOnlyDictionary<uint, PsinStructDef> Structs { get; init; } = new Dictionary<uint, PsinStructDef>();
    public IReadOnlyDictionary<uint, PsinEnumDef> Enums { get; init; } = new Dictionary<uint, PsinEnumDef>();
    public IReadOnlyList<PsinDataBlock> DataBlocks { get; init; } = [];
    public IReadOnlyDictionary<uint, string> EmbeddedStrings { get; init; } = new Dictionary<uint, string>();
    public int RootBlockIndex { get; init; } = -1;
    public PsinNode? Root { get; init; }
    public string? DiagnosticNote { get; init; }

    public string ResolveName(uint hash, Func<uint, string?>? external = null)
    {
        if (hash == 0) return "0x00000000";
        if (EmbeddedStrings.TryGetValue(hash, out var local)) return local;
        if (external?.Invoke(hash) is { Length: > 0 } ext) return ext;
        return $"0x{hash:x8}";
    }

    public static PsinDocument? TryParse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || !data.StartsWith("PSIN"u8))
            return null;

        // Detect section header endianness by validating the first section's length against the buffer.
        uint lenBe = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        uint lenLe = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        bool bigEndian;
        if (lenBe >= 8 && lenBe <= (uint)data.Length && (lenLe < 8 || lenLe > (uint)data.Length))
            bigEndian = true;
        else if (lenLe >= 8 && lenLe <= (uint)data.Length && (lenBe < 8 || lenBe > (uint)data.Length))
            bigEndian = false;
        else
            bigEndian = lenBe >= 8 && lenBe <= (uint)data.Length;

        var sections = ScanSections(data, bigEndian);
        if (sections.Count == 0)
            return null;

        var embeddedStrings = new Dictionary<uint, string>();
        foreach (var sec in sections)
        {
            if (sec.Tag is "STRF" or "STRS" or "STRE" or "STRL" or "PSTR")
                ExtractStrings(data.Slice(sec.Offset + 8, Math.Max(0, sec.Length - 8)), embeddedStrings);
        }

        var structs = new Dictionary<uint, PsinStructDef>();
        var enums = new Dictionary<uint, PsinEnumDef>();
        if (sections.FirstOrDefault(s => s.Tag == "PSCH") is { } psch)
            ParseSchemaSection(data.Slice(psch.Offset + 8, Math.Max(0, psch.Length - 8)), bigEndian, structs, enums);

        var blocks = new List<PsinDataBlock>();
        int rootBlock = -1;
        if (sections.FirstOrDefault(s => s.Tag == "PMAP") is { } pmap)
            rootBlock = ParseMapSection(data.Slice(pmap.Offset + 8, Math.Max(0, pmap.Length - 8)), bigEndian, blocks);

        PsinNode? root = null;
        string? note = null;
        var dataSection = sections.FirstOrDefault(s => s.Tag == "PSIN");
        if (dataSection is not null && blocks.Count > 0)
        {
            int idx = rootBlock >= 0 && rootBlock < blocks.Count ? rootBlock : 0;
            var payload = data.Slice(dataSection.Offset + 8, Math.Max(0, dataSection.Length - 8));
            int budget = MaxNodes;
            root = DecodeBlock(payload, blocks, idx, structs, enums, bigEndian, depth: 0, ref budget);
            if (root is null)
                note = "Parsed PSIN sections and schema, but root block type has no matching schema entry.";
        }
        else if (structs.Count == 0 && blocks.Count == 0)
        {
            note = "PSIN container parsed; compact/custom payload layout without classic PSCH/PMAP tables.";
        }

        return new PsinDocument
        {
            IsBigEndian = bigEndian,
            TotalBytes = data.Length,
            Sections = sections,
            Structs = structs,
            Enums = enums,
            DataBlocks = blocks,
            EmbeddedStrings = embeddedStrings,
            RootBlockIndex = rootBlock,
            Root = root,
            DiagnosticNote = note,
        };
    }

    private static List<PsinSection> ScanSections(ReadOnlySpan<byte> data, bool bigEndian)
    {
        var list = new List<PsinSection>();
        int pos = 0;
        while (pos + 8 <= data.Length && list.Count < 64)
        {
            var tagSpan = data.Slice(pos, 4);
            if (!IsPrintableTag(tagSpan))
                break;
            uint len = ReadU32(data, pos + 4, bigEndian);
            if (len < 8 || (long)pos + len > data.Length)
                break;
            string tag = Encoding.ASCII.GetString(tagSpan);
            list.Add(new PsinSection(tag, pos, (int)len, bigEndian));
            pos += (int)len;
        }
        return list;
    }

    private static bool IsPrintableTag(ReadOnlySpan<byte> tag)
    {
        for (int i = 0; i < 4; i++)
            if (tag[i] < 0x20 || tag[i] > 0x7E)
                return false;
        return true;
    }

    private static void ExtractStrings(ReadOnlySpan<byte> body, Dictionary<uint, string> dest)
    {
        int start = 0;
        while (start < body.Length)
        {
            int zero = body[start..].IndexOf((byte)0);
            int len = zero < 0 ? body.Length - start : zero;
            if (len is >= 2 and <= 256)
            {
                var slice = body.Slice(start, len);
                bool ok = true;
                for (int i = 0; i < slice.Length; i++)
                    if (slice[i] < 0x20 || slice[i] > 0x7E) { ok = false; break; }
                if (ok)
                {
                    string text = Encoding.ASCII.GetString(slice);
                    dest.TryAdd(Joaat.Hash(text), text);
                }
            }
            if (zero < 0) break;
            start += zero + 1;
        }
    }

    private static void ParseSchemaSection(
        ReadOnlySpan<byte> body,
        bool bigEndian,
        Dictionary<uint, PsinStructDef> structs,
        Dictionary<uint, PsinEnumDef> enums)
    {
        if (body.Length < 4) return;
        uint count = ReadU32(body, 0, bigEndian);
        if (count == 0 || count > 8192) return;

        int indexStart = 4;
        long indexBytes = (long)count * 8;
        if (indexStart + indexBytes > body.Length) return;

        for (int i = 0; i < count; i++)
        {
            int idxOff = indexStart + i * 8;
            uint nameHash = ReadU32(body, idxOff, bigEndian);
            int entryOff = (int)ReadU32(body, idxOff + 4, bigEndian);
            // Offsets in PSCH are relative to the start of the PSCH section (including 8-byte header) or body.
            int local = entryOff >= 8 && entryOff - 8 < body.Length ? entryOff - 8 : entryOff;
            if (local < 0 || local + 8 > body.Length) continue;

            byte kind = body[local];
            if (kind == 0) // Struct
            {
                if (local + 12 > body.Length) continue;
                ushort flags = ReadU16(body, local + 2, bigEndian);
                int fieldCount = ReadU16(body, local + 4, bigEndian);
                int structSize = (int)ReadU32(body, local + 8, bigEndian);
                if (fieldCount > 1024 || local + 12 + fieldCount * 16 > body.Length) continue;

                var fields = new List<PsinFieldDef>(fieldCount);
                for (int f = 0; f < fieldCount; f++)
                {
                    int fo = local + 12 + f * 16;
                    uint fHash = ReadU32(body, fo, bigEndian);
                    byte fType = body[fo + 4];
                    byte fSub = body[fo + 5];
                    ushort fFlags = ReadU16(body, fo + 6, bigEndian);
                    int fOffset = (int)ReadU32(body, fo + 8, bigEndian);
                    uint fRef = ReadU32(body, fo + 12, bigEndian);
                    fields.Add(new PsinFieldDef(fHash, fType, fSub, fFlags, fOffset, fRef));
                }
                structs.TryAdd(nameHash, new PsinStructDef(nameHash, structSize, flags, fields));
            }
            else if (kind == 1) // Enum
            {
                int valueCount = (int)ReadU32(body, local + 4, bigEndian);
                if (valueCount < 0 || valueCount > 4096 || local + 8 + valueCount * 8 > body.Length) continue;
                var values = new List<PsinEnumValue>(valueCount);
                for (int v = 0; v < valueCount; v++)
                {
                    int vo = local + 8 + v * 8;
                    uint vHash = ReadU32(body, vo, bigEndian);
                    int vVal = unchecked((int)ReadU32(body, vo + 4, bigEndian));
                    values.Add(new PsinEnumValue(vHash, vVal));
                }
                enums.TryAdd(nameHash, new PsinEnumDef(nameHash, values));
            }
        }
    }

    private static int ParseMapSection(ReadOnlySpan<byte> body, bool bigEndian, List<PsinDataBlock> blocks)
    {
        if (body.Length < 8) return -1;
        int rootId = (int)ReadU32(body, 0, bigEndian);
        uint count = ReadU32(body, 4, bigEndian);
        if (count > 16_384 || 8L + count * 12L > body.Length) return -1;

        for (int i = 0; i < count; i++)
        {
            int o = 8 + i * 12;
            uint typeHash = ReadU32(body, o, bigEndian);
            int offset = (int)ReadU32(body, o + 4, bigEndian);
            int length = (int)ReadU32(body, o + 8, bigEndian);
            if (offset < 0 || length < 0) continue;
            blocks.Add(new PsinDataBlock(i, typeHash, offset, length));
        }

        // PMAP rootId is 1-based in classic PSO files; fall back to 0-based if 0.
        if (rootId > 0 && rootId <= blocks.Count) return rootId - 1;
        if (rootId == 0 && blocks.Count > 0) return 0;
        return -1;
    }

    private static PsinNode? DecodeBlock(
        ReadOnlySpan<byte> payload,
        IReadOnlyList<PsinDataBlock> blocks,
        int blockIndex,
        IReadOnlyDictionary<uint, PsinStructDef> structs,
        IReadOnlyDictionary<uint, PsinEnumDef> enums,
        bool bigEndian,
        int depth,
        ref int budget)
    {
        if (depth > MaxDepth || budget <= 0 || blockIndex < 0 || blockIndex >= blocks.Count)
            return null;
        var blk = blocks[blockIndex];
        if (blk.Offset < 0 || blk.Offset + blk.Length > payload.Length)
            return null;
        if (!structs.TryGetValue(blk.TypeHash, out var def))
            return null;

        return DecodeStruct(payload, blocks, blockIndex, blk.Offset, def, structs, enums, bigEndian, depth, ref budget);
    }

    private static PsinObjectNode DecodeStruct(
        ReadOnlySpan<byte> payload,
        IReadOnlyList<PsinDataBlock> blocks,
        int blockIndex,
        int baseOffset,
        PsinStructDef def,
        IReadOnlyDictionary<uint, PsinStructDef> structs,
        IReadOnlyDictionary<uint, PsinEnumDef> enums,
        bool bigEndian,
        int depth,
        ref int budget)
    {
        budget--;
        var fields = new List<(uint, string, PsinNode)>(def.Fields.Count);
        foreach (var f in def.Fields)
        {
            if (budget <= 0) break;
            int off = baseOffset + f.Offset;
            var (typeName, node) = DecodeField(payload, blocks, off, f, structs, enums, bigEndian, depth, ref budget);
            fields.Add((f.NameHash, typeName, node));
        }
        return new PsinObjectNode(def.NameHash, blockIndex, baseOffset, fields);
    }

    private static (string TypeName, PsinNode Node) DecodeField(
        ReadOnlySpan<byte> payload,
        IReadOnlyList<PsinDataBlock> blocks,
        int off,
        PsinFieldDef f,
        IReadOnlyDictionary<uint, PsinStructDef> structs,
        IReadOnlyDictionary<uint, PsinEnumDef> enums,
        bool bigEndian,
        int depth,
        ref int budget)
    {
        if (off < 0 || off >= payload.Length)
            return ("oob", new PsinScalarNode("oob", "<out of bounds>"));

        switch (f.Type)
        {
            case 0x00: // Bool
                return ("bool", new PsinScalarNode("bool", payload[off] != 0 ? "true" : "false"));
            case 0x01: // SByte
                return ("int8", new PsinScalarNode("int8", ((sbyte)payload[off]).ToString(CultureInfo.InvariantCulture)));
            case 0x02: // Byte
                return ("uint8", new PsinScalarNode("uint8", payload[off].ToString(CultureInfo.InvariantCulture)));
            case 0x03: // Int16
                return off + 2 <= payload.Length
                    ? ("int16", new PsinScalarNode("int16", unchecked((short)ReadU16(payload, off, bigEndian)).ToString(CultureInfo.InvariantCulture)))
                    : ("int16", new PsinScalarNode("int16", "<eof>"));
            case 0x04: // UInt16
                return off + 2 <= payload.Length
                    ? ("uint16", new PsinScalarNode("uint16", ReadU16(payload, off, bigEndian).ToString(CultureInfo.InvariantCulture)))
                    : ("uint16", new PsinScalarNode("uint16", "<eof>"));
            case 0x05: // Int32
                return off + 4 <= payload.Length
                    ? ("int32", new PsinScalarNode("int32", unchecked((int)ReadU32(payload, off, bigEndian)).ToString(CultureInfo.InvariantCulture)))
                    : ("int32", new PsinScalarNode("int32", "<eof>"));
            case 0x06: // UInt32
                return off + 4 <= payload.Length
                    ? ("uint32", new PsinScalarNode("uint32", ReadU32(payload, off, bigEndian).ToString(CultureInfo.InvariantCulture)))
                    : ("uint32", new PsinScalarNode("uint32", "<eof>"));
            case 0x07: // Float
                return off + 4 <= payload.Length
                    ? ("float", new PsinScalarNode("float", ReadF32(payload, off, bigEndian).ToString("G7", CultureInfo.InvariantCulture)))
                    : ("float", new PsinScalarNode("float", "<eof>"));
            case 0x08: // Vec2
                return off + 8 <= payload.Length
                    ? ("vec2", new PsinScalarNode("vec2", FormatVec(payload, off, 2, bigEndian)))
                    : ("vec2", new PsinScalarNode("vec2", "<eof>"));
            case 0x09: // Vec3
                return off + 12 <= payload.Length
                    ? ("vec3", new PsinScalarNode("vec3", FormatVec(payload, off, 3, bigEndian)))
                    : ("vec3", new PsinScalarNode("vec3", "<eof>"));
            case 0x0A: // Vec4
                return off + 16 <= payload.Length
                    ? ("vec4", new PsinScalarNode("vec4", FormatVec(payload, off, 4, bigEndian)))
                    : ("vec4", new PsinScalarNode("vec4", "<eof>"));
            case 0x0B: // Hash / StringHash
                if (off + 4 <= payload.Length)
                {
                    uint h = ReadU32(payload, off, bigEndian);
                    return ("hash", new PsinScalarNode("hash", $"0x{h:x8}", h));
                }
                return ("hash", new PsinScalarNode("hash", "<eof>"));
            case 0x0C: // Inline String
                return ("string", new PsinScalarNode("string", ReadCString(payload, off, 256)));
            case 0x0D: // Enum
                if (off + 4 <= payload.Length)
                {
                    int v = unchecked((int)ReadU32(payload, off, bigEndian));
                    if (enums.TryGetValue(f.ReferenceKey, out var ed))
                    {
                        var match = ed.Values.FirstOrDefault(x => x.Value == v);
                        if (match is not null)
                            return ("enum", new PsinScalarNode("enum", $"0x{match.NameHash:x8} ({v})", match.NameHash));
                    }
                    return ("enum", new PsinScalarNode("enum", v.ToString(CultureInfo.InvariantCulture)));
                }
                return ("enum", new PsinScalarNode("enum", "<eof>"));
            case 0x0E: // Nested Struct
                if (depth < MaxDepth && structs.TryGetValue(f.ReferenceKey, out var nested))
                    return ("struct", DecodeStruct(payload, blocks, -1, off, nested, structs, enums, bigEndian, depth + 1, ref budget));
                return ("struct", new PsinScalarNode("struct", $"0x{f.ReferenceKey:x8}"));
            case 0x0F: // Pointer to block
                if (off + 4 <= payload.Length)
                {
                    uint ptr = ReadU32(payload, off, bigEndian);
                    int targetBlock = (int)(ptr & 0xFFF) - 1;
                    if (ptr != 0 && depth < MaxDepth && DecodeBlock(payload, blocks, targetBlock, structs, enums, bigEndian, depth + 1, ref budget) is { } child)
                        return ("ptr", child);
                    return ("ptr", new PsinScalarNode("ptr", ptr == 0 ? "null" : $"block:{targetBlock}"));
                }
                return ("ptr", new PsinScalarNode("ptr", "<eof>"));
            case 0x10: // Array (blockIndex + count)
                if (off + 8 <= payload.Length)
                {
                    uint ptr = ReadU32(payload, off, bigEndian);
                    int count = (int)ReadU16(payload, off + 4, bigEndian);
                    int targetBlock = (int)(ptr & 0xFFF) - 1;
                    var items = new List<PsinNode>();
                    if (targetBlock >= 0 && targetBlock < blocks.Count && count > 0)
                    {
                        var blk = blocks[targetBlock];
                        if (structs.TryGetValue(blk.TypeHash, out var elemStruct) && elemStruct.Size > 0)
                        {
                            int take = Math.Min(count, MaxArrayItems);
                            for (int i = 0; i < take && budget > 0; i++)
                            {
                                int eo = blk.Offset + i * elemStruct.Size;
                                if (eo + elemStruct.Size > payload.Length) break;
                                items.Add(DecodeStruct(payload, blocks, targetBlock, eo, elemStruct, structs, enums, bigEndian, depth + 1, ref budget));
                            }
                        }
                    }
                    return ("array", new PsinArrayNode($"0x{f.ReferenceKey:x8}", items, count));
                }
                return ("array", new PsinScalarNode("array", "<eof>"));
            default:
                int takeBytes = Math.Min(8, payload.Length - off);
                return ($"type_0x{f.Type:x2}", new PsinScalarNode($"type_0x{f.Type:x2}", Convert.ToHexString(payload.Slice(off, takeBytes))));
        }
    }

    private static string FormatVec(ReadOnlySpan<byte> data, int off, int count, bool bigEndian)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(ReadF32(data, off + i * 4, bigEndian).ToString("G6", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static string ReadCString(ReadOnlySpan<byte> data, int off, int maxLen)
    {
        int avail = Math.Min(maxLen, data.Length - off);
        if (avail <= 0) return string.Empty;
        var slice = data.Slice(off, avail);
        int zero = slice.IndexOf((byte)0);
        if (zero >= 0) slice = slice[..zero];
        return Encoding.UTF8.GetString(slice);
    }

    private static ushort ReadU16(ReadOnlySpan<byte> b, int o, bool be) =>
        be ? BinaryPrimitives.ReadUInt16BigEndian(b[o..]) : BinaryPrimitives.ReadUInt16LittleEndian(b[o..]);

    private static uint ReadU32(ReadOnlySpan<byte> b, int o, bool be) =>
        be ? BinaryPrimitives.ReadUInt32BigEndian(b[o..]) : BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);

    private static float ReadF32(ReadOnlySpan<byte> b, int o, bool be) =>
        BitConverter.Int32BitsToSingle(unchecked((int)ReadU32(b, o, be)));
}
