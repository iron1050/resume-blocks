using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ResumeBlocks;

public abstract class Obs : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised whenever anything that is saved changes.</summary>
    public static event Action? Touched;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
        Touch();
    }
    public void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public static void Touch() => Touched?.Invoke();
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

public enum Kind { Summary, Experience, Project, Education, Skills, Other }

public static class Kinds
{
    public static string Plural(Kind k) => k switch
    {
        Kind.Project => "Projects",
        _ => k.ToString()
    };
    /// <summary>The usual heading for a section on a resume.</summary>
    public static string Heading(Kind k) => k == Kind.Skills ? "Technical Skills" : Plural(k);
    public static string LineName(Kind k) => k switch
    {
        Kind.Skills => "skill",
        Kind.Summary => "paragraph",
        _ => "bullet"
    };
}

// ---------- Library ----------

public class Line : Obs
{
    string _text = "";
    public string Id { get; set; } = NewId();
    public string Text { get => _text; set => Set(ref _text, value); }
}

public class Item : Obs
{
    string _title = "", _org = "", _place = "", _dates = "", _tags = "";
    bool _inUse;

    public string Id { get; set; } = NewId();
    public Kind Kind { get; set; }
    public string Title { get => _title; set { Set(ref _title, value); Raise(nameof(Display)); } }
    public string Org { get => _org; set { Set(ref _org, value); Raise(nameof(Detail)); } }
    public string Place { get => _place; set => Set(ref _place, value); }
    public string Dates { get => _dates; set { Set(ref _dates, value); Raise(nameof(Detail)); } }
    public string Tags { get => _tags; set => Set(ref _tags, value); }
    public ObservableCollection<Line> Lines { get; set; } = [];

    /// <summary>True when the open resume includes this item.</summary>
    [JsonIgnore] public bool InUse { get => _inUse; set { if (_inUse != value) { _inUse = value; Raise(nameof(InUse)); } } }

    [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(Title) ? "Untitled" : Title;
    [JsonIgnore] public string Detail => string.Join(", ", new[] { Org, Dates }.Where(s => !string.IsNullOrWhiteSpace(s)));
    [JsonIgnore] public string KindName => Kinds.Plural(Kind);
    [JsonIgnore] public bool HasDetails => Kind is not (Kind.Summary or Kind.Skills);
    [JsonIgnore] public string TitleLabel => Kind switch
    {
        Kind.Experience => "Job title",
        Kind.Project => "Project name",
        Kind.Education => "Degree or program",
        Kind.Skills => "Group name, such as Languages",
        Kind.Summary => "Name (only you see this)",
        _ => "Title"
    };
    [JsonIgnore] public string OrgLabel => Kind switch
    {
        Kind.Experience => "Company",
        Kind.Project => "Tools, such as Python, React",
        Kind.Education => "School",
        _ => "Organization"
    };
    [JsonIgnore] public string LinesLabel => Kind switch
    {
        Kind.Skills => "Skills",
        Kind.Summary => "Text",
        _ => "Bullets"
    };
    [JsonIgnore] public string LinesHint => Kind switch
    {
        Kind.Skills => "Paste a comma-separated list to add many at once.",
        Kind.Summary => "Keep several versions here and pick one per resume.",
        _ => "Paste several lines to add many at once. Ctrl+B bolds selected words."
    };
    [JsonIgnore] public string AddLineLabel => "Add " + Kinds.LineName(Kind);

    public bool Matches(string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            new[] { Title, Org, Place, Dates, Tags, KindName }.Concat(Lines.Select(l => l.Text))
                .Any(s => s.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
}

public class Contact : Obs
{
    string _name = "", _email = "", _phone = "", _place = "", _links = "";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Email { get => _email; set => Set(ref _email, value); }
    public string Phone { get => _phone; set => Set(ref _phone, value); }
    public string Place { get => _place; set => Set(ref _place, value); }
    public string Links { get => _links; set => Set(ref _links, value); }
}

// ---------- Resume ----------

/// <summary>A library line as used in one resume: on or off, and optionally reworded.</summary>
public class LineRef : Obs
{
    bool _on = true;
    string? _override;
    Line? _line;

    public string LineId { get; set; } = "";
    public bool On { get => _on; set => Set(ref _on, value); }
    public string? Override
    {
        get => _override;
        set { Set(ref _override, value); Raise(nameof(Text)); Raise(nameof(IsCustom)); }
    }

    [JsonIgnore] public Line? Line
    {
        get => _line;
        set
        {
            if (_line == value) return;
            if (_line != null) _line.PropertyChanged -= OnLine;
            _line = value;
            if (_line != null) _line.PropertyChanged += OnLine;
        }
    }
    void OnLine(object? s, PropertyChangedEventArgs e)
    {
        if (Override != null && Override == _line?.Text) Override = null;
        Raise(nameof(Text));
    }

    [JsonIgnore] public string Text
    {
        get => Override ?? Line?.Text ?? "";
        set => Override = value == Line?.Text ? null : value;
    }
    [JsonIgnore] public bool IsCustom => Override != null;
}

public class Entry : Obs
{
    static readonly HashSet<string> Collapsed = [];

    public string Id { get; set; } = NewId();
    public string ItemId { get; set; } = "";
    public ObservableCollection<LineRef> Lines { get; set; } = [];

    [JsonIgnore] public Item Item { get; set; } = null!;
    [JsonIgnore] public bool Expanded
    {
        get => !Collapsed.Contains(Id);
        set { if (value) Collapsed.Remove(Id); else Collapsed.Add(Id); Raise(nameof(Expanded)); }
    }
    [JsonIgnore] public string Count => Lines.Count == 0 ? "" : $"{Lines.Count(l => l.On)} of {Lines.Count}";

    public static Entry From(Item item) => new()
    {
        Item = item,
        ItemId = item.Id,
        Lines = new(item.Lines.Select(l => new LineRef { LineId = l.Id, Line = l }))
    };

    /// <summary>Match this entry's lines to the library's. New library lines arrive switched off.</summary>
    public void Sync()
    {
        foreach (var r in Lines.ToList())
        {
            r.Line = Item.Lines.FirstOrDefault(l => l.Id == r.LineId);
            if (r.Line == null) Lines.Remove(r);
        }
        foreach (var l in Item.Lines)
            if (Lines.All(r => r.LineId != l.Id))
                Lines.Add(new LineRef { LineId = l.Id, Line = l, On = false });
        Raise(nameof(Count));
    }
}

public class Section : Obs
{
    string _title = "";
    public string Id { get; set; } = NewId();
    public Kind Kind { get; set; } = Kind.Other;
    public string Title { get => _title; set => Set(ref _title, value); }
    public ObservableCollection<Entry> Entries { get; set; } = [];
}

public class Resume : Obs
{
    string _name = "", _template = "", _paper = "Letter";
    double _size = 11, _margin = 0.5;

    public string Id { get; set; } = NewId();
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Template { get => _template; set => Set(ref _template, value); }
    public string Paper { get => _paper; set => Set(ref _paper, value ?? "Letter"); }
    public double Size { get => _size; set => Set(ref _size, value); }
    public double Margin { get => _margin; set => Set(ref _margin, value); }
    public ObservableCollection<Section> Sections { get; set; } = [];

    public static Resume Blank(string name) => new()
    {
        Name = name,
        Template = ResumeBlocks.Template.Jake,
        Sections = new(new[] { Kind.Education, Kind.Experience, Kind.Project, Kind.Skills }
            .Select(k => new Section { Kind = k, Title = Kinds.Heading(k) }))
    };
}

public class Db
{
    public int Version { get; set; } = 1;
    public Contact Contact { get; set; } = new();
    public ObservableCollection<Item> Items { get; set; } = [];
    public ObservableCollection<Resume> Resumes { get; set; } = [];

    /// <summary>Reconnect resumes to library items after loading or after library edits.</summary>
    public void Link()
    {
        var byId = Items.ToDictionary(i => i.Id);
        foreach (var r in Resumes.Where(r => r.Template.Length == 0)) // saved before templates existed
        {
            var t = Template.Get(null);
            (r.Template, r.Size, r.Margin) = (t.Name, t.Size, t.Margin);
        }
        foreach (var section in Resumes.SelectMany(r => r.Sections))
            foreach (var e in section.Entries.ToList())
            {
                if (!byId.TryGetValue(e.ItemId, out var item)) { section.Entries.Remove(e); continue; }
                e.Item = item;
                e.Sync();
            }
        if (Resumes.Count == 0) Resumes.Add(Resume.Blank("My resume"));
    }

    /// <summary>Adds a copy of a resume.</summary>
    public Resume Copy(Resume resume, string name)
    {
        // Round-trip through JSON for a deep copy, then give everything its own identity.
        var copy = Store.FromJson(Store.ToJson(new Db { Items = Items, Resumes = [resume] })).Resumes[0];
        copy.Id = Obs.NewId();
        copy.Name = name;
        foreach (var section in copy.Sections)
        {
            section.Id = Obs.NewId();
            foreach (var entry in section.Entries) entry.Id = Obs.NewId();
        }
        Resumes.Add(copy);
        Link();
        return copy;
    }
}

public class Prefs
{
    public string? ResumeId { get; set; }
    public string? ExportDir { get; set; }
    public string? ImportModel { get; set; }
}

public class Store(string dir)
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    string DbPath => Path.Combine(dir, "library.json");
    string PrefsPath => Path.Combine(PrivateDir, "settings.json");

    /// <summary>
    /// Settings and the OpenRouter key. When installed as a Windows package this is the package's own storage, which
    /// Windows deletes on uninstall. The library stays in Documents. Otherwise everything is in one folder.
    /// </summary>
    public string PrivateDir { get; } = PackageDir(dir) ?? dir;

    static string? PackageDir(string dir)
    {
        int length = 0;
        if (GetCurrentPackageFamilyName(ref length, null) != 122) return null; // 122: there is a name, and it needs a buffer
        var name = new char[length];
        if (GetCurrentPackageFamilyName(ref length, name) != 0) return null;
        var mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", new string(name, 0, length - 1), "LocalState");
        try
        {
            Directory.CreateDirectory(mine);
            foreach (var file in new[] { "settings.json", "openrouter-key.bin" }) // left by a copy that wasn't installed
            {
                var (from, to) = (Path.Combine(dir, file), Path.Combine(mine, file));
                if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return mine;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFamilyName(ref int length, [Out] char[]? name);

    public static string ToJson(Db db) => JsonSerializer.Serialize(db, Json);
    public static Db FromJson(string json)
    {
        var db = JsonSerializer.Deserialize<Db>(json, Json) ?? new Db();
        db.Link();
        return db;
    }

    public Db Load(out string? problem)
    {
        problem = null;
        Directory.CreateDirectory(dir);
        if (!File.Exists(DbPath)) return FromJson("{}");
        try
        {
            var db = FromJson(File.ReadAllText(DbPath));
            File.Copy(DbPath, Path.Combine(dir, "library.backup.json"), true);
            return db;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or NullReferenceException)
        {
            var aside = $"library.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            File.Move(DbPath, Path.Combine(dir, aside));
            problem = $"Your library file couldn't be read. It was kept as {aside}, next to library.backup.json.";
            return FromJson("{}");
        }
    }

    /// <summary>The library for a change made while the app is closed. Unlike Load, leaves the backup and a damaged file alone.</summary>
    public string Read()
    {
        Directory.CreateDirectory(dir);
        if (!File.Exists(DbPath)) Save(ToJson(FromJson("{}")));
        return ToJson(FromJson(File.ReadAllText(DbPath)));
    }

    public void Save(string json) => WriteSafely(DbPath, json);

    public Prefs LoadPrefs()
    {
        try { return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(PrefsPath)) ?? new(); }
        catch { return new(); }
    }
    public void SavePrefs(Prefs p) => WriteSafely(PrefsPath, JsonSerializer.Serialize(p, Json));

    static void WriteSafely(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }
}
