/* RAGEFORGE - PSIN Metadata XML / JSON / Schema Formatters */

using System.Security;
using System.Text;
using System.Text.Json;

namespace RageForge.Core.Metadata;

public static class PsinFormatters
{
    public static string ToXml(PsinDocument doc, Func<uint, string?>? hashResolver = null)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        if (doc.Root is not null)
        {
            WriteXmlNode(sb, doc, "Root", doc.Root, 0, hashResolver);
        }
        else
        {
            sb.AppendLine($"<PsinDocument endian=\"{(doc.IsBigEndian ? "big" : "little")}\" bytes=\"{doc.TotalBytes}\" sections=\"{doc.Sections.Count}\" structs=\"{doc.Structs.Count}\" blocks=\"{doc.DataBlocks.Count}\">");
            if (!string.IsNullOrEmpty(doc.DiagnosticNote))
                sb.AppendLine($"  <!-- {EscapeXml(doc.DiagnosticNote)} -->");
            foreach (var sec in doc.Sections)
                sb.AppendLine($"  <Section tag=\"{EscapeXml(sec.Tag)}\" offset=\"0x{sec.Offset:X}\" length=\"{sec.Length}\" />");
            foreach (var blk in doc.DataBlocks)
                sb.AppendLine($"  <DataBlock index=\"{blk.Index}\" type=\"{EscapeXml(doc.ResolveName(blk.TypeHash, hashResolver))}\" offset=\"0x{blk.Offset:X}\" length=\"{blk.Length}\" />");
            sb.AppendLine("</PsinDocument>");
        }
        return sb.ToString();
    }

    private static void WriteXmlNode(StringBuilder sb, PsinDocument doc, string tag, PsinNode node, int indent, Func<uint, string?>? hashResolver)
    {
        string pad = new(' ', indent * 2);
        string safeTag = SanitizeXmlTag(tag);
        switch (node)
        {
            case PsinScalarNode s:
                string val = s.RawHash is { } rh ? doc.ResolveName(rh, hashResolver) : s.Value;
                sb.AppendLine($"{pad}<{safeTag} type=\"{EscapeXml(s.TypeName)}\">{EscapeXml(val)}</{safeTag}>");
                break;

            case PsinObjectNode obj:
                string typeName = doc.ResolveName(obj.TypeHash, hashResolver);
                if (obj.Fields.Count == 0)
                {
                    sb.AppendLine($"{pad}<{safeTag} type=\"{EscapeXml(typeName)}\" />");
                    break;
                }
                sb.AppendLine($"{pad}<{safeTag} type=\"{EscapeXml(typeName)}\">");
                foreach (var (fieldHash, _, child) in obj.Fields)
                    WriteXmlNode(sb, doc, doc.ResolveName(fieldHash, hashResolver), child, indent + 1, hashResolver);
                sb.AppendLine($"{pad}</{safeTag}>");
                break;

            case PsinArrayNode arr:
                if (arr.Items.Count == 0)
                {
                    sb.AppendLine($"{pad}<{safeTag} count=\"{arr.TotalCount}\" />");
                    break;
                }
                sb.AppendLine($"{pad}<{safeTag} count=\"{arr.TotalCount}\">");
                foreach (var item in arr.Items)
                    WriteXmlNode(sb, doc, "Item", item, indent + 1, hashResolver);
                if (arr.TotalCount > arr.Items.Count)
                    sb.AppendLine($"{pad}  <!-- {arr.TotalCount - arr.Items.Count} more items truncated -->");
                sb.AppendLine($"{pad}</{safeTag}>");
                break;
        }
    }

    public static string ToJson(PsinDocument doc, Func<uint, string?>? hashResolver = null)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", "PSIN");
            writer.WriteString("endian", doc.IsBigEndian ? "big" : "little");
            writer.WriteNumber("bytes", doc.TotalBytes);
            writer.WriteNumber("sectionsCount", doc.Sections.Count);
            writer.WriteNumber("structsCount", doc.Structs.Count);
            writer.WriteNumber("enumsCount", doc.Enums.Count);
            writer.WriteNumber("blocksCount", doc.DataBlocks.Count);
            if (!string.IsNullOrEmpty(doc.DiagnosticNote))
                writer.WriteString("note", doc.DiagnosticNote);

            if (doc.Root is not null)
            {
                writer.WritePropertyName("root");
                WriteJsonNode(writer, doc, doc.Root, hashResolver);
            }
            else
            {
                writer.WriteStartArray("sections");
                foreach (var sec in doc.Sections)
                {
                    writer.WriteStartObject();
                    writer.WriteString("tag", sec.Tag);
                    writer.WriteNumber("offset", sec.Offset);
                    writer.WriteNumber("length", sec.Length);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteJsonNode(Utf8JsonWriter w, PsinDocument doc, PsinNode node, Func<uint, string?>? hashResolver)
    {
        switch (node)
        {
            case PsinScalarNode s:
                w.WriteStringValue(s.RawHash is { } rh ? doc.ResolveName(rh, hashResolver) : s.Value);
                break;

            case PsinObjectNode obj:
                w.WriteStartObject();
                w.WriteString("$type", doc.ResolveName(obj.TypeHash, hashResolver));
                var used = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (fieldHash, _, child) in obj.Fields)
                {
                    string key = doc.ResolveName(fieldHash, hashResolver);
                    if (!used.Add(key))
                        key = $"{key}_{used.Count}";
                    w.WritePropertyName(key);
                    WriteJsonNode(w, doc, child, hashResolver);
                }
                w.WriteEndObject();
                break;

            case PsinArrayNode arr:
                w.WriteStartArray();
                foreach (var item in arr.Items)
                    WriteJsonNode(w, doc, item, hashResolver);
                w.WriteEndArray();
                break;
        }
    }

    public static string ToSchemaSummary(PsinDocument doc, Func<uint, string?>? hashResolver = null)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine($"PSIN Container ({doc.TotalBytes:N0} bytes, {(doc.IsBigEndian ? "Big-Endian" : "Little-Endian")})");
        if (!string.IsNullOrEmpty(doc.DiagnosticNote))
            sb.AppendLine($"Note: {doc.DiagnosticNote}");
        sb.AppendLine();

        sb.AppendLine($"Sections ({doc.Sections.Count}):");
        foreach (var s in doc.Sections)
            sb.AppendLine($"  {s.Tag,-6}  offset=0x{s.Offset:X8}  length={s.Length:N0}");

        if (doc.Structs.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Structs ({doc.Structs.Count}):");
            foreach (var st in doc.Structs.Values.Take(128))
            {
                sb.AppendLine($"  struct {doc.ResolveName(st.NameHash, hashResolver)} (size={st.Size}, fields={st.Fields.Count})");
                foreach (var f in st.Fields)
                    sb.AppendLine($"    +0x{f.Offset:X4}  {doc.ResolveName(f.NameHash, hashResolver),-28}  type=0x{f.Type:X2}  ref=0x{f.ReferenceKey:X8}");
            }
        }

        if (doc.Enums.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Enums ({doc.Enums.Count}):");
            foreach (var en in doc.Enums.Values.Take(64))
            {
                sb.AppendLine($"  enum {doc.ResolveName(en.NameHash, hashResolver)} ({en.Values.Count} values)");
                foreach (var v in en.Values.Take(32))
                    sb.AppendLine($"    {doc.ResolveName(v.NameHash, hashResolver),-28} = {v.Value}");
            }
        }

        if (doc.DataBlocks.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Data Blocks ({doc.DataBlocks.Count}, root={doc.RootBlockIndex}):");
            foreach (var b in doc.DataBlocks.Take(128))
                sb.AppendLine($"  [{b.Index,3}]  type={doc.ResolveName(b.TypeHash, hashResolver),-24}  offset=0x{b.Offset:X8}  len={b.Length:N0}");
        }

        if (doc.EmbeddedStrings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Embedded Strings ({doc.EmbeddedStrings.Count}):");
            foreach (var kv in doc.EmbeddedStrings.Take(64))
                sb.AppendLine($"  0x{kv.Key:x8}  {kv.Value}");
        }

        return sb.ToString();
    }

    private static string SanitizeXmlTag(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "Node";
        var sb = new StringBuilder(raw.Length + 2);
        if (!char.IsLetter(raw[0]) && raw[0] != '_')
            sb.Append('_');
        foreach (char c in raw)
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
        return sb.ToString();
    }

    private static string EscapeXml(string text) => SecurityElement.Escape(text) ?? string.Empty;
}
