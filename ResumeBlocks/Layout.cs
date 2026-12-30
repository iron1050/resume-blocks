using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace ResumeBlocks;

// All measurements are in points (1/72 inch) from the top left of the page.
// The on-screen preview and the PDF both draw exactly these pages.

public record GlyphText(GlyphTypeface Face, double Size, double X, double Baseline, ushort[] Ids, Rune[] Runes, bool Blue = false)
{
    public double Width => Ids.Sum(i => Face.AdvanceWidths[i]) * Size;
}
public record LinkArea(Rect Area, string Uri);

public class PageLayout
{
    public double Width, Height;
    public List<GlyphText> Text = [];
    public List<Rect> Rules = [];
    public List<LinkArea> Links = [];
}

public static class Fonts
{
    static readonly string[] Fallbacks = ["Segoe UI", "Segoe UI Symbol", "Microsoft YaHei", "Malgun Gothic"];
    static readonly Dictionary<(string, bool, bool), GlyphTypeface?> Cache = [];

    /// <summary>Font files that ship inside the app: regular, bold, italic, bold italic.</summary>
    static readonly Dictionary<string, string[]> Bundled = new()
    {
        [Template.ComputerModern] = ["cmunrm", "cmunbx", "cmunti", "cmunbi"],
        [Template.Charter] = ["XCharter-Roman", "XCharter-Bold", "XCharter-Italic", "XCharter-BoldItalic"]
    };

    static GlyphTypeface? Get(string family, bool bold, bool italic)
    {
        if (Cache.TryGetValue((family, bold, italic), out var hit)) return hit;
        if (Bundled.TryGetValue(family, out var files))
            return Cache[(family, bold, italic)] = new GlyphTypeface(new Uri($"pack://application:,,,/Fonts/{files[(bold ? 1 : 0) + (italic ? 2 : 0)]}.otf"));
        var tf = new Typeface(new FontFamily(family), italic ? FontStyles.Italic : FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        return Cache[(family, bold, italic)] = tf.TryGetGlyphTypeface(out var g) ? g : null;
    }

    public static (GlyphTypeface face, ushort id) Find(string family, bool bold, bool italic, Rune rune)
    {
        foreach (var name in Fallbacks.Prepend(family))
            if (Get(name, bold, italic) is { } face && face.CharacterToGlyphMap.TryGetValue(rune.Value, out var id) && id != 0)
                return (face, id);
        var last = Get(family, bold, false) ?? Get("Segoe UI", bold, false)!;
        return (last, last.CharacterToGlyphMap['?']);
    }
}

/// <summary>A standard resume template. Measurements in LayoutEngine come from each template's LaTeX source.</summary>
public class Template(string name, string font, double size, double margin)
{
    public string Name => name;
    public string Font => font;
    public double Size => size;
    public double Margin => margin;

    public const string Jake = "Jake's Resume", Bajaj = "Sourabh Bajaj", Faang = "FAANGPath", Engineering = "EngineeringResumes";
    public const string ComputerModern = "CMU Serif", Charter = "XCharter";
    public static readonly Template[] All =
    [
        new(Jake, ComputerModern, 11, 0.5),
        new(Bajaj, ComputerModern, 11, 0.5),
        new(Faang, ComputerModern, 11, 0.4),
        new(Engineering, Charter, 10, 0.8)
    ];
    public static Template Get(string? name) => All.FirstOrDefault(t => t.Name == name) ?? All[0];

    /// <summary>Jake's and Bajaj's print bullets one step smaller than headings.</summary>
    public double BodyScale => Name is Jake or Bajaj ? 10 / 11.0 : 1;
    public override string ToString() => Name; // what screen readers announce
}

public partial class LayoutEngine
{
    readonly record struct Atom(GlyphTypeface Face, ushort Id, Rune Rune, double Size, string? Link)
    {
        public double Width => Face.AdvanceWidths[Id] * Size;
    }
    record Row(double Before, double Height, bool KeepNext, Action<PageLayout, double> Draw);

    readonly Template _t;
    readonly double _size, _body, _k, _margin, _width, _height, _content;
    readonly List<Row> _rows = [];

    LayoutEngine(Resume r, double size, double margin)
    {
        _t = Template.Get(r.Template);
        _size = size;
        _body = size * _t.BodyScale;
        _k = size / _t.Size; // spacing shrinks along with the text
        _margin = margin * 72;
        (_width, _height) = r.Paper == "A4" ? (595.28, 841.89) : (612, 792);
        _content = _width - 2 * _margin;
    }

    public static List<PageLayout> Build(Contact c, Resume r) => Build(c, r, r.Size, r.Margin);
    public static List<PageLayout> Build(Contact c, Resume r, double size, double margin)
    {
        var e = new LayoutEngine(r, size, margin);
        e.Header(c);
        foreach (var s in r.Sections) e.Section(s);
        return e.Paginate();
    }

    // ---------- content ----------

    static string Join(string separator, params string[] parts) => string.Join(separator, parts.Where(p => p.Length > 0));

    void Header(Contact c)
    {
        string name = Clean(c.Name), email = Clean(c.Email), phone = Clean(c.Phone), place = Clean(c.Place);
        var links = c.Links.Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries).Select(Clean).Where(l => l.Length > 0).ToArray();
        switch (_t.Name)
        {
            case Template.Bajaj:
                Split(Atoms(name, 14.4 * _k, true), email.Length > 0 ? [.. Atoms("Email: ", _size), .. Atoms(email, _size, link: LinkFor(email))] : [], 0, 0, 0, false);
                Split(Contacts(" | ", _size, [place, .. links]), phone.Length > 0 ? Atoms("Mobile: " + phone, _size) : [], 0, 0, 0, false);
                break;
            case Template.Faang:
                Paragraph(Atoms(name.ToUpperInvariant(), 17.3 * _k, true), 0, 0, 0, false, true);
                Paragraph(Contacts(" ⋄ ", _size, [phone, place]), 0, 0, 5 * _k, false, true);
                Paragraph(Contacts(" ⋄ ", _size, [email, .. links]), 0, 0, 3 * _k, false, true);
                break;
            case Template.Engineering:
                Paragraph(Atoms(name, 25 * _k), 0, 0, 0, false, true);
                Paragraph(Contacts("  |  ", _size, [place, email, phone, .. links]), 0, 0, 3 * _k, false, true);
                break;
            default:
                Paragraph(Atoms(name, 24.9 * _k, true), 0, 0, 0, false, true);
                Paragraph(Contacts(" | ", _body, [place, phone, email, .. links]), 0, 0, 1 * _k, false, true);
                break;
        }
    }
    List<Atom> Contacts(string separator, double size, string[] parts)
    {
        var atoms = new List<Atom>();
        foreach (var part in parts.Where(p => p.Length > 0))
        {
            if (atoms.Count > 0) atoms.AddRange(Atoms(separator, size));
            atoms.AddRange(Atoms(part, size, link: LinkFor(part)));
        }
        return atoms;
    }

    void Section(Section s)
    {
        int heading = _rows.Count;
        if (Clean(s.Title) is { Length: > 0 } title)
        {
            var (atoms, before) = _t.Name switch
            {
                Template.Faang => (Atoms(title.ToUpperInvariant(), _size, true), 10 * _k),
                Template.Engineering => (Atoms(title, 12 * _k, true), 8.5 * _k),
                _ => (SmallCaps(title, 12 * _k), 9 * _k)
            };
            Paragraph(atoms, 0, 0, before, true);
            _rows.Add(new Row(0.5, 0.5, true, (p, y) => p.Rules.Add(new Rect(_margin, y, _content, 0.4))));
        }
        int body = _rows.Count;
        double labels = _t.Name == Template.Faang
            ? s.Entries.Where(e => e.Item.Kind == Kind.Skills).Select(e => Atoms(Clean(e.Item.Title), _size, true).Sum(a => a.Width)).DefaultIfEmpty().Max() : 0;
        foreach (var e in s.Entries) Entry(e, _rows.Count == body, Math.Min(labels, _content / 3));
        if (_rows.Count == body) _rows.RemoveRange(heading, body - heading); // nothing to show
    }

    void Entry(Entry e, bool first, double labels)
    {
        var item = e.Item;
        string title = Clean(item.Title), org = Clean(item.Org), place = Clean(item.Place), dates = Clean(item.Dates);
        var lines = e.Lines.Where(l => l.On).Select(l => Clean(l.Text)).Where(t => t.Length > 0).ToList();
        bool jake = _t.Name == Template.Jake, bajaj = _t.Name == Template.Bajaj;
        double indent = jake ? 10.8 * _k : bajaj ? 12 * _k : 0, inset = jake || bajaj ? 5.4 * _k : 0;
        double gap = first ? 4 * _k : 6 * _k;

        if (item.Kind == Kind.Summary)
        {
            foreach (var t in lines) { Paragraph(Rich(t), jake || bajaj ? indent : 0, inset, gap, false); gap = 3 * _k; }
            return;
        }
        if (item.Kind == Kind.Skills)
        {
            if (lines.Count == 0) return;
            var list = Rich(string.Join(", ", lines));
            if (_t.Name == Template.Faang && labels > 0)
            {
                int at = _rows.Count;
                double column = labels + 20 * _k;
                Paragraph(list, column, 0, first ? gap : 0, false);
                Beside(at, [.. Atoms(title, _size, true), .. Atoms(" ", _size)], 0);
                return;
            }
            if (title.Length > 0) list = [.. Atoms(title, _body, true), .. Atoms(": ", _body), .. list];
            int row = _rows.Count;
            Paragraph(list, indent, inset, first ? gap : bajaj ? 2.5 * _k : jake ? 0 : 4 * _k, false);
            if (bajaj) Beside(row, Atoms("• ", _size), 2 * _k);
            return;
        }

        List<Atom> left, right, left2 = [], right2 = [];
        if (jake || bajaj)
        {
            if (item.Kind == Kind.Project)
            {
                var tools = Join(", ", org, place);
                left = Atoms(title, _body, true);
                if (tools.Length > 0) left = [.. left, .. Atoms(title.Length > 0 ? " | " : "", _body), .. Atoms(tools, _body, italic: true)];
                right = Atoms(dates, _size);
            }
            else
            {
                // Jake leads education with the school and jobs with the role; Bajaj leads both with the organization.
                bool orgFirst = org.Length > 0 && (bajaj || item.Kind == Kind.Education);
                var (a, b, c, d) = orgFirst ? (org, place, title, dates) : (title, dates, org, place);
                if (a.Length == 0) (a, c) = (c, "");
                if (c.Length == 0 && b.Length == 0) (b, d) = (d, "");
                (left, right) = (Atoms(a, _size, true), Atoms(b, _size));
                (left2, right2) = (Atoms(c, _body, italic: true), Atoms(d, _body, italic: true));
            }
        }
        else if (_t.Name == Template.Faang && item.Kind is not (Kind.Project or Kind.Education))
        {
            (left, right) = (Atoms(title, _size, true), Atoms(dates, _size));
            (left2, right2) = (Atoms(org, _size), Atoms(place, _size, italic: true));
        }
        else
        {
            bool school = item.Kind == Kind.Education && _t.Name == Template.Engineering && org.Length > 0;
            var (lead, rest) = school ? (org, title) : (title, org);
            if (item.Kind == Kind.Education) place = ""; // these two templates have no spot for a school's location
            rest = Join(_t.Name == Template.Engineering ? " – " : ", ", rest, place);
            left = [.. Atoms(lead, _size, true), .. Atoms(lead.Length > 0 && rest.Length > 0 ? ", " : "", _size), .. Atoms(rest, _size)];
            right = Atoms(dates, _size);
        }

        int top = _rows.Count;
        bool two = left2.Count + right2.Count > 0;
        if (left.Count + right.Count > 0) { Split(left, right, indent, inset, gap, two || lines.Count > 0); gap = 0; }
        if (two) { Split(left2, right2, indent, inset, gap, lines.Count > 0); gap = 0; }
        if (bajaj && _rows.Count > top) Beside(top, Atoms("• ", _size), 2 * _k);

        var (mark, markSize, text, between) = _t.Name switch
        {
            Template.Jake => ("• ", _body * .75, 34 * _k, 2 * _k),
            Template.Bajaj => ("◦ ", _body, 34 * _k, 2 * _k),
            Template.Faang => ("• ", _size, 27 * _k, 1.5 * _k),
            _ => ("• ", _size * .9, 10 * _k, 2.8 * _k)
        };
        var dot = Atoms(mark, markSize);
        foreach (var t in lines)
        {
            int at = _rows.Count;
            Paragraph(Rich(t), text, inset, Math.Max(gap, between), false);
            Beside(at, dot, Math.Max(0, text - dot.Sum(a => a.Width) - 2.5 * _k));
            gap = 0;
        }
    }

    /// <summary>One line with text at both ends. The left side wraps before it reaches the right.</summary>
    void Split(List<Atom> left, List<Atom> right, double indent, double inset, double before, bool keepNext)
    {
        if (left.Count + right.Count == 0) return;
        int at = _rows.Count;
        double width = right.Sum(a => a.Width);
        Paragraph(left.Count > 0 ? left : Atoms(" ", right[0].Size), indent, inset + (width > 0 ? width + 14 : 0), before, keepNext);
        // The space in front keeps the two ends apart for programs that read the text without its positions.
        if (width > 0)
        {
            var spaced = Atoms(" ", right[0].Size);
            Beside(at, [.. spaced, .. right, .. spaced], _content - inset - width - spaced.Sum(a => a.Width));
        }
    }

    /// <summary>Adds text on the same line as an existing row.</summary>
    void Beside(int index, List<Atom> atoms, double x)
    {
        var row = _rows[index];
        bool before = x < _content / 3; // keep reading order: bullets and labels come before their text
        _rows[index] = row with
        {
            Draw = (p, y) =>
            {
                if (before) Put(p, atoms, _margin + x, y, row.Height);
                row.Draw(p, y);
                if (!before) Put(p, atoms, _margin + x, y, row.Height);
            }
        };
    }
    // ---------- text ----------

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex Bold();
    static string Clean(string? s) =>
        new(Spaces().Replace(s ?? "", " ").Trim().Where(c => !char.IsControl(c) && c is not ('\u200b' or '\ufeff' or '\ufe0f')).ToArray());

    static string? LinkFor(string s)
    {
        if (s.Contains(' ') || !s.Contains('.')) return null;
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return s;
        if (s.Contains('@') && !s.Contains('/')) return "mailto:" + s;
        return s.Any(char.IsLetter) ? "https://" + s : null;
    }

    /// <summary>Capitals, with the letters that were lowercase drawn smaller.</summary>
    List<Atom> SmallCaps(string text, double size) =>
        text.SelectMany(c => Atoms(char.ToUpperInvariant(c).ToString(), char.IsLower(c) ? size * .78 : size)).ToList();

    List<Atom> Atoms(string text, double size, bool bold = false, bool italic = false, string? link = null) =>
        text.EnumerateRunes().Select(r =>
        {
            var (face, id) = Fonts.Find(_t.Font, bold, italic, r);
            return new Atom(face, id, r, size, link);
        }).ToList();

    List<Atom> Rich(string text)
    {
        var result = new List<Atom>();
        int pos = 0;
        foreach (Match m in Bold().Matches(text))
        {
            result.AddRange(Atoms(text[pos..m.Index], _body));
            result.AddRange(Atoms(m.Groups[1].Value, _body, true));
            pos = m.Index + m.Length;
        }
        result.AddRange(Atoms(text[pos..], _body));
        return result;
    }

    void Paragraph(List<Atom> atoms, double indent, double reserveRight, double before, bool keepNext, bool center = false)
    {
        if (atoms.Count == 0) return;
        double max = _content - indent - reserveRight, height = atoms.Max(a => a.Size) * 1.2;
        var lines = new List<List<Atom>>();
        int start = 0;
        while (start < atoms.Count)
        {
            double w = 0;
            int i = start, space = -1;
            for (; i < atoms.Count; i++)
            {
                bool isSpace = atoms[i].Rune.Value == ' ';
                w += atoms[i].Width;
                if (isSpace) space = i;
                else if (w > max && i > start) break;
            }
            int end = i, next = i;
            if (i < atoms.Count && space > start) (end, next) = (space, space + 1);
            while (end > start && atoms[end - 1].Rune.Value == ' ') end--;
            if (end > start) lines.Add(atoms.GetRange(start, end - start));
            start = next;
            while (start < atoms.Count && lines.Count > 0 && atoms[start].Rune.Value == ' ') start++;
        }
        if (lines.Count == 0) lines.Add(atoms);
        for (int n = 0; n < lines.Count; n++)
        {
            var line = lines[n];
            double lineWidth = line.Sum(a => a.Width);
            // An unseen space ends every line, so text read without positions does not run lines together.
            line = [.. line, .. Atoms(" ", line[^1].Size)];
            // Never strand the first or last line of a paragraph on its own page.
            bool keep = n == lines.Count - 1 ? keepNext : n == 0 || n == lines.Count - 2;
            _rows.Add(new Row(n == 0 ? before : 0, height, keep, (p, y) => Put(p, line, _margin + indent + (center ? (max - lineWidth) / 2 : 0), y, height)));
        }
    }

    void Put(PageLayout page, List<Atom> atoms, double x, double top, double height)
    {
        for (int i = 0; i < atoms.Count;)
        {
            var a = atoms[i];
            int j = i;
            while (j < atoms.Count && ReferenceEquals(atoms[j].Face, a.Face) && atoms[j].Size == a.Size && atoms[j].Link == a.Link) j++;
            var run = atoms.GetRange(i, j - i);
            var text = new GlyphText(a.Face, a.Size, x, top + height * .78, run.Select(r => r.Id).ToArray(), run.Select(r => r.Rune).ToArray(),
                a.Link != null && _t.Name == Template.Faang);
            page.Text.Add(text);
            double w = text.Width;
            if (a.Link != null && _t.Name == Template.Jake) page.Rules.Add(new Rect(x, text.Baseline + a.Size * .14, w, 0.4));
            if (a.Link != null) page.Links.Add(new LinkArea(new Rect(x, top, w, height), a.Link));
            x += w;
            i = j;
        }
    }

    List<PageLayout> Paginate()
    {
        PageLayout NewPage() => new() { Width = _width, Height = _height };
        var pages = new List<PageLayout> { NewPage() };
        double y = _margin, bottom = _height - _margin + 0.01, room = _height - 2 * _margin;
        for (int i = 0; i < _rows.Count; i++)
        {
            bool atTop = y == _margin;
            double need = _rows[i].Before + _rows[i].Height;
            for (int j = i; _rows[j].KeepNext && j + 1 < _rows.Count; j++) need += _rows[j + 1].Before + _rows[j + 1].Height;
            if (need > room) need = _rows[i].Before + _rows[i].Height;
            if (!atTop && y + need > bottom) { pages.Add(NewPage()); y = _margin; atTop = true; }
            if (!atTop) y += _rows[i].Before;
            _rows[i].Draw(pages[^1], y);
            y += _rows[i].Height;
        }
        return pages;
    }
}

/// <summary>Draws one laid-out page on screen.</summary>
public class PageView : FrameworkElement
{
    const double Scale = 96.0 / 72;
    readonly PageLayout _page;
    public PageView(PageLayout page) { _page = page; Width = page.Width * Scale; Height = page.Height * Scale; }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
        var ppd = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var r in _page.Rules)
            dc.DrawRectangle(Brushes.Black, null, new Rect(r.X * Scale, r.Y * Scale, r.Width * Scale, r.Height * Scale));
        foreach (var t in _page.Text)
        {
            var size = t.Size * Scale;
            dc.DrawGlyphRun(t.Blue ? Brushes.Blue : Brushes.Black, new GlyphRun(t.Face, 0, false, size, ppd, t.Ids,
                new Point(t.X * Scale, t.Baseline * Scale), t.Ids.Select(i => t.Face.AdvanceWidths[i] * size).ToArray(),
                null, null, null, null, null, null));
        }
    }
}
