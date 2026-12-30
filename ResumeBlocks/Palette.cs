using System.Windows;
using System.Windows.Input;

namespace ResumeBlocks;

/// <summary>One search result: a resume or a library item. Line is the bullet that matched, if that's what did.</summary>
public record Hit(object Target, string Title, string Detail, string Label, int Rank, Line? Line = null)
{
    public Item? Item => Target as Item;
}

// The Ctrl+K search over resumes and the library.
public partial class MainWindow
{
    IInputElement? _focusBefore;

    void OnOpenPalette(object? s, RoutedEventArgs? e)
    {
        _focusBefore = Keyboard.FocusedElement;
        Palette.Visibility = Visibility.Visible;
        PaletteBox.Text = "";
        FillPalette();
        FocusSoon(() => PaletteBox);
    }
    void ClosePalette(bool restoreFocus)
    {
        Palette.Visibility = Visibility.Collapsed;
        PaletteList.ItemsSource = null;
        if (restoreFocus) _focusBefore?.Focus();
        _focusBefore = null;
    }

    void OnPaletteText(object s, System.Windows.Controls.TextChangedEventArgs e) { if (Palette.IsVisible) FillPalette(); }
    void FillPalette()
    {
        var words = PaletteBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _db.Resumes.Select(r => Find(r, words)).Concat(_db.Items.OrderBy(i => i.Kind).Select(i => Find(i, words)))
            .OfType<Hit>().OrderBy(h => h.Rank).ToList(); // a stable sort, so resumes come first among equals
        PaletteList.ItemsSource = hits;
        PaletteList.SelectedIndex = hits.Count > 0 ? 0 : -1;
        if (hits.Count > 0) PaletteList.ScrollIntoView(hits[0]);
        PaletteEmpty.Visibility = hits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static bool Has(string text, string word) => text.Contains(word, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>0 when the title starts with the search, 1 when it has every word, null otherwise.</summary>
    static int? TitleRank(string title, string[] words) =>
        words.Length == 0 || title.StartsWith(string.Join(' ', words), StringComparison.CurrentCultureIgnoreCase) ? 0
        : words.All(w => Has(title, w)) ? 1 : null;

    Hit? Find(Resume r, string[] words)
    {
        var title = string.IsNullOrWhiteSpace(r.Name) ? "Untitled" : r.Name;
        var entries = r.Sections.SelectMany(s => s.Entries).ToList();
        var about = r == _resume ? "Open now" : $"{entries.Count} {(entries.Count == 1 ? "item" : "items")}, {r.Template}";
        if (TitleRank(title, words) is { } rank) return new(r, title, about, "Resume", rank);

        // Otherwise, look through what the resume shows.
        var parts = entries.SelectMany(e => new[] { e.Item.Display, e.Item.Org }.Concat(e.Lines.Where(l => l.On).Select(l => l.Text))).ToList();
        if (!words.All(w => Has(title, w) || parts.Any(p => Has(p, w)))) return null;
        var missing = words.First(w => !Has(title, w));
        return new(r, title, "Includes: " + Plain(parts.First(p => Has(p, missing))), "Resume", 4);
    }

    static Hit? Find(Item i, string[] words)
    {
        if (TitleRank(i.Display, words) is { } rank) return new(i, i.Display, i.Detail, i.KindName, rank);
        if (!i.Matches(string.Join(' ', words))) return null;
        var head = string.Join(' ', i.Title, i.Org, i.Place, i.Dates, i.Tags, i.KindName);
        if (words.FirstOrDefault(w => !Has(head, w)) is not { } inLine) return new(i, i.Display, i.Detail, i.KindName, 2);
        var line = i.Lines.First(l => Has(l.Text, inLine));
        return new(i, i.Display, Plain(line.Text), i.KindName, 3, line);
    }
    static string Plain(string text) => text.Replace("**", "");

    void Go(Hit hit)
    {
        ClosePalette(false);
        if (hit.Target is Resume r)
        {
            if (r != _resume) { Commit(); Select(r); BlockScroll.ScrollToTop(); }
            ResumePicker.Focus();
        }
        else if (hit.Item is { } item)
        {
            Edit(item);
            FocusSoon(() => hit.Line != null ? BoxFor(ItemPane, hit.Line) : ItemTitle);
        }
    }

    /// <summary>While the search is open it gets every shortcut, so none can change what's behind it.</summary>
    void OnPaletteKey(KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        int step = e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 8, Key.PageUp => -8, _ => 0 };
        if (step != 0 && PaletteList.Items.Count > 0)
        {
            int count = PaletteList.Items.Count, to = PaletteList.SelectedIndex + step;
            PaletteList.SelectedIndex = Math.Abs(step) == 1 ? (to + count) % count : Math.Clamp(to, 0, count - 1);
            PaletteList.ScrollIntoView(PaletteList.SelectedItem);
        }
        else if (e.Key == Key.Escape || ctrl && e.Key == Key.K) ClosePalette(true);
        else if (e.Key == Key.Enter && PaletteList.SelectedItem is Hit hit)
        {
            if (!ctrl) Go(hit);
            else if (hit.Item is { } item) ToggleUse(item); // stays open, to add several in a row
        }
        else if (e.Key is not (Key.Tab or Key.Enter) && !(ctrl && e.Key is (Key.E or Key.F or Key.B))) return; // typing
        e.Handled = true;
    }
    void OnPaletteClick(object s, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Hit hit) { Go(hit); e.Handled = true; }
    }
    void OnPaletteBackdrop(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Palette) { ClosePalette(true); e.Handled = true; }
    }

    // ---------- renaming ----------

    void OnRename(object? s, RoutedEventArgs? e)
    {
        BlockScroll.ScrollToTop();
        FocusSoon(() => ResumeName);
        Dispatcher.BeginInvoke(ResumeName.SelectAll, System.Windows.Threading.DispatcherPriority.Input);
    }
}
