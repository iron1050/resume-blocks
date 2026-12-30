using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Navigation;
using Microsoft.Win32;

namespace ResumeBlocks;

// Review rows are plain objects: editing them must not mark the library as changed.
public class ReviewLine
{
    public bool On { get; set; } = true;
    public string Text { get; set; } = "";
}
public class ReviewItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    bool _on = true;
    public bool On { get => _on; set { _on = value; PropertyChanged?.Invoke(this, new(nameof(On))); } }
    public Kind Kind { get; set; }
    public string KindName => Kinds.Plural(Kind);
    public bool HasDetails => Kind is not (Kind.Summary or Kind.Skills);
    public string Title { get; set; } = "";
    public string Org { get; set; } = "";
    public string Place { get; set; } = "";
    public string Dates { get; set; } = "";
    public string Tags { get; set; } = "";
    public List<ReviewLine> Lines { get; set; } = [];
    public Item? Existing { get; set; }
    public string Note { get; set; } = "";
}

public partial class ImportWindow : Window
{
    readonly Db _db;
    readonly Prefs _prefs;
    readonly string _keyPath;
    readonly ObservableCollection<FileInfo> _files = [];
    CancellationTokenSource? _cancel;
    string? _key;
    Found? _found;

    /// <summary>What was added, for the main window's status text. Null if nothing was.</summary>
    public string? Summary { get; private set; }

    public ImportWindow(Db db, Prefs prefs, string dataDir, IEnumerable<string> files)
    {
        InitializeComponent();
        _db = db;
        _prefs = prefs;
        _keyPath = Path.Combine(dataDir, "openrouter-key.bin");
        _key = LoadKey();
        FileList.ItemsSource = _files;
        ModelBox.Text = prefs.ImportModel ?? "";
        LoadModels();
        AddFiles(files);
        Refresh();
    }

    async void LoadModels()
    {
        try
        {
            var models = await Importer.Models(CancellationToken.None);
            var text = ModelBox.Text; // filling the list must not lose what is typed
            ModelBox.ItemsSource = models;
            ModelBox.Text = text;
        }
        catch (Exception)
        {
            ModelHint.Text = "Couldn't load the model list. Type a model's name as it appears on openrouter.ai/models.";
        }
    }

    void Refresh()
    {
        if (StartButton == null) return; // still being built
        KeyPane.Visibility = _key == null ? Visibility.Visible : Visibility.Collapsed;
        SavedKey.Visibility = _key != null ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = _files.Count > 0 && ModelBox.Text.Trim().Length > 0 && (_key != null || KeyBox.Password.Trim().Length > 0);
    }
    void ShowPane(UIElement pane)
    {
        foreach (UIElement p in new UIElement[] { ChoosePane, WorkPane, ReviewPane })
            p.Visibility = p == pane ? Visibility.Visible : Visibility.Collapsed;
    }
    void Complain(string? message)
    {
        Problem.Text = message ?? "";
        Problem.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- choosing files ----------

    void AddFiles(IEnumerable<string> paths)
    {
        var skipped = new List<string>();
        foreach (var p in paths)
        {
            if (!Importer.Extensions.Contains(Path.GetExtension(p).ToLowerInvariant())) { skipped.Add(Path.GetFileName(p)); continue; }
            if (_files.All(f => !f.FullName.Equals(p, StringComparison.OrdinalIgnoreCase))) _files.Add(new FileInfo(p));
        }
        Complain(skipped.Count == 0 ? null : $"Can't read {string.Join(", ", skipped)}. Save it as a PDF and add that instead.");
        Refresh();
    }
    void OnChoose(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Choose resumes",
            Filter = "Resumes|" + string.Join(";", Importer.Extensions.Select(x => "*" + x)) + "|All files|*.*"
        };
        if (d.ShowDialog(this) == true) AddFiles(d.FileNames);
    }
    void OnRemoveFile(object s, RoutedEventArgs e) { _files.Remove((FileInfo)((FrameworkElement)s).DataContext); Refresh(); }
    void OnDragOver(object s, DragEventArgs e)
    {
        bool ok = ChoosePane.IsVisible && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    void OnDrop(object s, DragEventArgs e)
    {
        if (ChoosePane.IsVisible && e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
    }

    // ---------- OpenRouter key ----------

    string? LoadKey()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(_keyPath), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }
    void OnForgetKey(object s, RoutedEventArgs e) { ForgetKey(); Refresh(); KeyBox.Focus(); }
    void ForgetKey() { _key = null; try { File.Delete(_keyPath); } catch (IOException) { } }
    void OnInput(object s, RoutedEventArgs e) => Refresh();
    void OnLink(object s, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    // ---------- breaking down ----------

    async void OnStart(object s, RoutedEventArgs e)
    {
        Complain(null);
        bool typed = _key == null;
        var key = _key ?? KeyBox.Password.Trim();
        var model = ModelBox.Text.Trim();
        var info = (ModelBox.ItemsSource as List<ModelInfo>)?.FirstOrDefault(m => m.Id == model);
        ShowPane(WorkPane);
        _cancel = new CancellationTokenSource();
        try
        {
            if (key.Any(c => c is < '!' or > '~')) throw new ImportException("That key has characters that don't belong. Paste it again.", true);
            var paths = _files.Select(f => f.FullName).ToList();
            var token = _cancel.Token;
            _found = await Task.Run(() => Importer.Run(paths, key, model, info, token));
            _prefs.ImportModel = model;
            if (typed)
            {
                File.WriteAllBytes(_keyPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
                _key = key;
            }
            ShowReview(_found);
        }
        catch (OperationCanceledException) { ShowPane(ChoosePane); }
        catch (ImportException ex)
        {
            if (ex.BadKey) ForgetKey();
            ShowPane(ChoosePane);
            Complain(ex.Message);
        }
        catch (Exception ex)
        {
            ShowPane(ChoosePane);
            Complain("The import failed: " + ex.Message);
        }
        finally { _cancel = null; Refresh(); }
    }
    void OnStop(object s, RoutedEventArgs e) => _cancel?.Cancel();
    void OnClosing(object? s, CancelEventArgs e) => _cancel?.Cancel();

    // ---------- review ----------

    static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    void ShowReview(Found found)
    {
        var rows = new List<ReviewItem>();
        foreach (var f in found.Items)
        {
            var match = f.Kind == Kind.Summary ? null
                : _db.Items.FirstOrDefault(i => i.Kind == f.Kind && Norm(i.Title) == Norm(f.Title) && Norm(i.Org) == Norm(f.Organization));
            var known = _db.Items.Where(i => match != null ? i == match : i.Kind == f.Kind && f.Kind == Kind.Summary)
                .SelectMany(i => i.Lines).Select(l => Norm(l.Text)).ToHashSet();
            var fresh = f.Lines.Where(l => !known.Contains(Norm(l))).ToList();
            if (fresh.Count == 0 && (match != null || f.Kind == Kind.Summary)) continue; // already in the library
            var noun = Kinds.LineName(f.Kind) + (fresh.Count == 1 ? "" : "s");
            rows.Add(new ReviewItem
            {
                Kind = f.Kind, Title = f.Title, Org = f.Organization, Place = f.Location, Dates = f.Dates, Tags = f.Tags,
                Lines = fresh.Select(l => new ReviewLine { Text = l }).ToList(),
                Existing = match,
                Note = match == null ? "" : $"Already in your library. Adds {fresh.Count} new {noun}."
            });
        }
        if (rows.Count == 0)
        {
            ShowPane(ChoosePane);
            Complain("Everything in these resumes is already in your library.");
            return;
        }
        ReviewList.ItemsSource = rows.OrderBy(r => r.Kind).ToList();
        var c = found.Contact;
        UseContact.Visibility = c.Name.Length + c.Email.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UseContact.Content = $"Fill in contact details for {(c.Name.Length > 0 ? c.Name : c.Email)}";
        UseContact.ToolTip = "Only fills fields you've left empty.";
        UseContact.IsChecked = true;
        if (found.Cost is { } cost)
            ReviewHint.Text += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" This import cost ${cost:0.00####}.");
        ShowPane(ReviewPane);
    }

    void OnAdd(object s, RoutedEventArgs e)
    {
        int added = 0, updated = 0;
        foreach (var r in ((List<ReviewItem>)ReviewList.ItemsSource).Where(r => r.On))
        {
            var lines = r.Lines.Where(l => l.On && l.Text.Trim().Length > 0).Select(l => new Line { Text = l.Text.Trim() });
            if (r.Existing != null) { foreach (var l in lines) r.Existing.Lines.Add(l); updated++; }
            else
            {
                _db.Items.Add(new Item
                {
                    Kind = r.Kind, Title = r.Title.Trim(), Org = r.Org.Trim(), Place = r.Place.Trim(),
                    Dates = r.Dates.Trim(), Tags = r.Tags.Trim(), Lines = new(lines)
                });
                added++;
            }
        }
        if (UseContact is { IsVisible: true, IsChecked: true } && _found != null)
        {
            var (to, from) = (_db.Contact, _found.Contact);
            if (to.Name.Length == 0) to.Name = from.Name;
            if (to.Email.Length == 0) to.Email = from.Email;
            if (to.Phone.Length == 0) to.Phone = from.Phone;
            if (to.Place.Length == 0) to.Place = from.Location;
            if (to.Links.Length == 0) to.Links = from.Links;
        }
        Summary = $"Added {added} {(added == 1 ? "item" : "items")} to your library" + (updated > 0 ? $", updated {updated}" : "");
        DialogResult = true;
    }
}
