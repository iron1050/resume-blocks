using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;

namespace ResumeBlocks;

/// <summary>Writes laid-out pages as a PDF with embedded font subsets and selectable, searchable text.</summary>
public static class Pdf
{
    class Font
    {
        public required string Name;
        public required int Id;
        public SortedDictionary<ushort, Rune> Used = [];
    }

    static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    static string Hex(string s) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(s)) + ">";

    /// <summary>
    /// The used glyphs of a PostScript-flavored OpenType font, or null for a TrueType one. The outlines are repacked as a
    /// CID-keyed font, the form PDF viewers expect here; Windows' own viewer refuses the plain one.
    /// </summary>
    static byte[]? CffSubset(GlyphTypeface face, ICollection<ushort> used)
    {
        byte[] font;
        using (var stream = face.GetFontStream())
        using (var copy = new MemoryStream()) { stream.CopyTo(copy); font = copy.ToArray(); }
        static int U(byte[] b, int at, int size) { int v = 0; for (int i = 0; i < size; i++) v = v << 8 | b[at + i]; return v; }
        if (U(font, 0, 4) != 0x4F54544F) return null; // "OTTO"

        byte[] cff = [];
        for (int i = 0, tables = U(font, 4, 2); i < tables; i++)
        {
            int entry = 12 + 16 * i, start = U(font, entry + 8, 4);
            if (Encoding.ASCII.GetString(font, entry, 4) == "CFF ") cff = font[start..(start + U(font, entry + 12, 4))];
        }

        // ---- reading: an INDEX is a count, an offset size, count + 1 offsets, then the data they point into
        (List<byte[]> items, int end) Index(int pos)
        {
            int count = U(cff, pos, 2);
            if (count == 0) return ([], pos + 2);
            int size = cff[pos + 2], data = pos + 2 + (count + 1) * size;
            int At(int i) => data + U(cff, pos + 3 + i * size, size);
            return (Enumerable.Range(0, count).Select(i => cff[At(i)..At(i + 1)]).ToList(), At(count));
        }
        // A DICT is operands followed by their operator. Two-byte operators are returned as 1200 + the second byte.
        static Dictionary<int, int[]> Dict(byte[] d)
        {
            var result = new Dictionary<int, int[]>();
            var operands = new List<int>();
            for (int p = 0; p < d.Length;)
            {
                int b = d[p++];
                if (b <= 21) { result[b == 12 ? 1200 + d[p++] : b] = [.. operands]; operands.Clear(); }
                else if (b == 28) { operands.Add((short)U(d, p, 2)); p += 2; }
                else if (b == 29) { operands.Add(U(d, p, 4)); p += 4; }
                else if (b == 30) { while ((d[p] & 15) != 15) p++; p++; operands.Add(0); }
                else if (b <= 246) operands.Add(b - 139);
                else if (b <= 250) operands.Add((b - 247) * 256 + d[p++] + 108);
                else operands.Add(-(b - 251) * 256 - d[p++] - 108);
            }
            return result;
        }
        var tops = Index(Index(cff[2]).end);
        var top = Dict(tops.items[0]);
        var globalSubrs = Index(Index(tops.end).end).items;
        var glyphs = Index(top[17][0]).items;
        int privateSize = top[18][0], privateStart = top[18][1];
        var priv = cff[privateStart..(privateStart + privateSize)];
        int subrsAt = Dict(priv).TryGetValue(19, out var o) ? o[0] : 0; // counted from the start of the private data
        var subrs = subrsAt > 0 ? Index(privateStart + subrsAt).items : [];

        // ---- writing
        static byte[] Pack(IReadOnlyList<byte[]> items)
        {
            if (items.Count == 0) return [0, 0];
            var ms = new MemoryStream();
            void Int(int v, int size) { for (int i = size - 1; i >= 0; i--) ms.WriteByte((byte)(v >> 8 * i)); }
            Int(items.Count, 2);
            ms.WriteByte(4);
            int at = 1;
            Int(at, 4);
            foreach (var item in items) Int(at += item.Length, 4);
            foreach (var item in items) ms.Write(item);
            return ms.ToArray();
        }
        // Every number takes five bytes, so the size of a DICT doesn't depend on the offsets in it.
        static byte[] Entry(int op, params int[] operands) =>
        [
            .. operands.SelectMany(v => new[] { (byte)29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }),
            .. op >= 1200 ? new[] { (byte)12, (byte)(op - 1200) } : [(byte)op]
        ];

        int n = glyphs.Count;
        byte[] header = [1, 0, 4, 4], name = Pack(["ResumeBlocks"u8.ToArray()]), strings = Pack(["Adobe"u8.ToArray(), "Identity"u8.ToArray()]);
        byte[] globals = Pack(globalSubrs);
        byte[] charset = [2, 0, 1, (byte)(n - 2 >> 8), (byte)(n - 2)];
        byte[] select = [3, 0, 1, 0, 0, 0, (byte)(n >> 8), (byte)n];
        byte[] chars = Pack(glyphs.Select((g, i) => i == 0 || used.Contains((ushort)i) ? g : [14]).ToList()); // 14 is an empty glyph
        byte[] Top(int charsetAt, int selectAt, int charsAt, int fontsAt) => Pack([[
            .. Entry(1230, 391, 392, 0), .. top.TryGetValue(5, out var box) ? Entry(5, box) : [], .. Entry(1234, n),
            .. Entry(15, charsetAt), .. Entry(17, charsAt), .. Entry(1236, fontsAt), .. Entry(1237, selectAt)]]);
        byte[] FontList(int privateAt) => Pack([Entry(18, privateSize, privateAt)]);

        int a = header.Length + name.Length + Top(0, 0, 0, 0).Length + strings.Length + globals.Length;
        int s = a + charset.Length, c = s + select.Length, f = c + chars.Length, p = f + FontList(0).Length;
        return
        [
            .. header, .. name, .. Top(a, s, c, f), .. strings, .. globals, .. charset, .. select, .. chars, .. FontList(p), .. priv,
            .. subrsAt > 0 ? [.. new byte[subrsAt - privateSize], .. Pack(subrs)] : Array.Empty<byte>()
        ];
    }
    public static byte[] Write(IReadOnlyList<PageLayout> pages, string title, string author)
    {
        var objects = new List<byte[]?>();
        int Reserve() { objects.Add(null); return objects.Count; }
        void Fill(int id, string body) => objects[id - 1] = Encoding.Latin1.GetBytes(body);
        int Add(string body) { int id = Reserve(); Fill(id, body); return id; }
        int AddStream(byte[] data, string extra = "")
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(data);
            var head = Encoding.Latin1.GetBytes($"<< /Length {ms.Length} /Filter /FlateDecode {extra}>>\nstream\n");
            int id = Reserve();
            objects[id - 1] = [.. head, .. ms.ToArray(), .. "\nendstream"u8];
            return id;
        }

        int catalog = Reserve(), tree = Reserve();
        var fonts = new Dictionary<GlyphTypeface, Font>(ReferenceEqualityComparer.Instance);
        var pageIds = new List<int>();

        foreach (var page in pages)
        {
            var sb = new StringBuilder();
            foreach (var r in page.Rules)
                sb.Append($"{N(r.X)} {N(page.Height - r.Bottom)} {N(r.Width)} {N(r.Height)} re f\n");
            sb.Append("BT\n");
            GlyphText? last = null;
            foreach (var t in page.Text)
            {
                if (!fonts.TryGetValue(t.Face, out var f))
                    fonts[t.Face] = f = new Font { Name = "F" + (fonts.Count + 1), Id = Reserve() };
                for (int i = 0; i < t.Ids.Length; i++) f.Used.TryAdd(t.Ids[i], t.Runes[i]);
                if (t.Blue != (last?.Blue ?? false)) sb.Append(t.Blue ? "0 0 1 rg\n" : "0 g\n");
                sb.Append($"/{f.Name} {N(t.Size)} Tf ");
                // Runs that touch carry on from the last one, so no reader splits a word where its style changes.
                if (last == null || last.Baseline != t.Baseline || Math.Abs(last.X + last.Width - t.X) > 0.01)
                    sb.Append($"1 0 0 1 {N(t.X)} {N(page.Height - t.Baseline)} Tm ");
                last = t;
                sb.Append('<');
                foreach (var id in t.Ids) sb.Append(id.ToString("X4"));
                sb.Append("> Tj\n");
            }
            sb.Append("ET\n");
            int content = AddStream(Encoding.Latin1.GetBytes(sb.ToString()));

            var links = page.Links.Select(l =>
            {
                var uri = new StringBuilder();
                foreach (var b in Encoding.UTF8.GetBytes(l.Uri))
                    uri.Append(b is (byte)'(' or (byte)')' or (byte)'\\' or < 33 or > 126 ? $"%{b:X2}" : ((char)b).ToString());
                return Add($"<< /Type /Annot /Subtype /Link /Border [0 0 0] /Rect [{N(l.Area.X)} {N(page.Height - l.Area.Bottom)} {N(l.Area.Right)} {N(page.Height - l.Area.Y)}] /A << /S /URI /URI ({uri}) >> >>");
            }).ToList();
            // Every page names the shared resources object, which is written once all fonts are known.
            pageIds.Add(Add($"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 {N(page.Width)} {N(page.Height)}] /Resources @RES@ /Contents {content} 0 R /Annots [{string.Join(" ", links.Select(i => i + " 0 R"))}] >>"));
        }

        foreach (var (face, f) in fonts) WriteFont(face, f);
        int resources = Add($"<< /Font << {string.Join(" ", fonts.Values.Select(f => $"/{f.Name} {f.Id} 0 R"))} >> >>");
        foreach (var id in pageIds)
            Fill(id, Encoding.Latin1.GetString(objects[id - 1]!).Replace("@RES@", $"{resources} 0 R"));

        Fill(tree, $"<< /Type /Pages /Count {pageIds.Count} /Kids [{string.Join(" ", pageIds.Select(i => i + " 0 R"))}] >>");
        Fill(catalog, $"<< /Type /Catalog /Pages {tree} 0 R /ViewerPreferences << /DisplayDocTitle true >> >>");
        int info = Add($"<< /Title {Hex(title)} /Author {Hex(author)} /Producer (Resume Blocks) >>");

        using var file = new MemoryStream();
        void W(string s) => file.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(file.Position);
            W($"{i + 1} 0 obj\n");
            file.Write(objects[i]!);
            W("\nendobj\n");
        }
        long xref = file.Position;
        W($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return file.ToArray();

        void WriteFont(GlyphTypeface face, Font f)
        {
            var ids = f.Used.Keys.ToList();
            var cff = CffSubset(face, f.Used.Keys);
            int fontFile;
            if (cff != null) fontFile = AddStream(cff, "/Subtype /CIDFontType0C ");
            else
            {
                var subset = face.ComputeSubset(new List<ushort>(ids) { 0 });
                fontFile = AddStream(subset, $"/Length1 {subset.Length} ");
            }
            var en = CultureInfo.GetCultureInfo("en-US");
            string family = face.FamilyNames.TryGetValue(en, out var fam) ? fam : "Font";
            string style = face.FaceNames.TryGetValue(en, out var fac) ? fac : "Regular";
            string tag = string.Concat(Enumerable.Range(0, 6).Select(k => (char)('A' + (f.Id * 7 + k * 5) % 26)));
            string name = tag + "+" + new string((family + "-" + style).Where(char.IsAsciiLetterOrDigit).ToArray());

            int descriptor = Add($"<< /Type /FontDescriptor /FontName /{name} /Flags 4 /FontBBox [-500 -300 1500 1000] /ItalicAngle 0 " +
                $"/Ascent {N(face.Baseline * 1000)} /Descent {N(-(face.Height - face.Baseline) * 1000)} /CapHeight {N(face.CapsHeight * 1000)} " +
                $"/StemV {(face.Weight.ToOpenTypeWeight() > 500 ? 140 : 80)} /{(cff != null ? "FontFile3" : "FontFile2")} {fontFile} 0 R >>");
            string widths = string.Join(" ", ids.Select(i => $"{i} [{N(face.AdvanceWidths[i] * 1000)}]"));
            int cid = Add($"<< /Type /Font /Subtype /{(cff != null ? "CIDFontType0" : "CIDFontType2")} /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/FontDescriptor {descriptor} 0 R /DW 1000 /W [{widths}]{(cff != null ? "" : " /CIDToGIDMap /Identity")} >>");

            var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
                "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            foreach (var chunk in f.Used.Chunk(100))
            {
                map.Append($"{chunk.Length} beginbfchar\n");
                foreach (var (id, rune) in chunk)
                    map.Append($"<{id:X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(rune.ToString()))}>\n");
                map.Append("endbfchar\n");
            }
            map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
            int unicode = AddStream(Encoding.Latin1.GetBytes(map.ToString()));
            Fill(f.Id, $"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{cid} 0 R] /ToUnicode {unicode} 0 R >>");
        }
    }
}
