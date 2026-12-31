using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ResumeBlocks;

public partial class MainWindow : Window
{
    readonly Store _store;
    readonly Prefs _prefs;
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Stack<(string json, string resumeId)> _undo = new(), _redo = new();
    Db _db = null!;
    Resume _resume = null!;
    string _saved = "";
    string? _lastPdf;
    bool _drawPending, _loading;

    public MainWindow(Store store)
    {
        InitializeComponent();
        _store = store;
        _prefs = store.LoadPrefs();
        var db = store.Load(out var problem);
        _saved = Store.ToJson(db);

        TemplatePicker.ItemsSource = ResumeBlocks.Template.All;
        SizePicker.ItemsSource = new[] { 9, 9.5, 10, 10.5, 11, 11.5, 12 };
        MarginPicker.ItemsSource = new[] { 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0 };
        PaperPicker.ItemsSource = new[] { "Letter", "A4" };

        Drag.Attach(this, Overlay);
        Drag.CanDrop = CanDrop;
        Drag.Dropped = Dropped;
        Drag.Nudged = Nudged;
        Drag.Clicked = Clicked;
        Drag.Label = p => p switch { Section s => s.Title, Entry e => e.Item.Display, Item i => i.Display, LineRef r => r.Text, Line l => l.Text, _ => "" };
        PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            e.Handled = true;
            Dispatcher.BeginInvoke(() => Import(files)); // let the drop finish before opening a dialog
        };

        // WPF moves a fixed step per wheel event whatever its size, which makes touchpads jump. Follow the real distance.
        PreviewMouseWheel += (_, e) =>
        {
            for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ScrollViewer { ScrollableHeight: > 0, CanContentScroll: false } sv)
                {
                    sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta * .5);
                    e.Handled = true;
                    return;
                }
        };

        _saveTimer.Tick += (_, _) => Commit();
        Obs.Touched += OnTouched;
        Open(db, _prefs.ResumeId);
        ShowUndo();
        if (problem != null) Say(problem);
    }

    // ---------- state ----------

    void Open(Db db, string? resumeId)
    {
        _db = db;
        var view = new ListCollectionView(_db.Items) { CustomSort = Comparer<object>.Create((a, b) =>
        {
            var (x, y) = ((Item)a, (Item)b);
            return x.Kind != y.Kind ? x.Kind.CompareTo(y.Kind) : _db.Items.IndexOf(x).CompareTo(_db.Items.IndexOf(y));
        }) };
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Item.KindName)));
        ItemList.ItemsSource = view;
        ContactPane.DataContext = _db.Contact;
        _loading = true;
        ResumePicker.ItemsSource = _db.Resumes;
        _loading = false;
        Select(_db.Resumes.FirstOrDefault(r => r.Id == resumeId) ?? _db.Resumes[0]);
        OnSearch(null, null);
    }

    void Select(Resume r)
    {
        _resume = r;
        _loading = true;
        ResumePicker.SelectedItem = r;
        BlockPane.DataContext = StyleBar.DataContext = r;
        TemplatePicker.SelectedItem = ResumeBlocks.Template.Get(r.Template);
        _loading = false;
        MarkInUse();
        Draw();
    }

    void OnTouched()
    {
        if (_loading) return;
        _saveTimer.Stop();
        _saveTimer.Start();
        Draw();
    }

    /// <summary>Save pending changes and make them one undo step.</summary>
    void Commit()
    {
        _saveTimer.Stop();
        var json = Store.ToJson(_db);
        if (json != _saved)
        {
            _undo.Push((_saved, _resume.Id));
            _redo.Clear();
            _saved = json;
            Save(json);
        }
        ShowUndo();
    }
    void Save(string json)
    {
        try { _store.Save(json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Couldn't save your library: " + e.Message); }
    }
    void ShowUndo() { UndoButton.IsEnabled = _undo.Count > 0; RedoButton.IsEnabled = _redo.Count > 0; }

    void OnUndo(object? s, RoutedEventArgs? e) => TimeTravel(_undo, _redo, "Undone");
    void OnRedo(object? s, RoutedEventArgs? e) => TimeTravel(_redo, _undo, "Redone");
    void TimeTravel(Stack<(string json, string resumeId)> from, Stack<(string json, string resumeId)> to, string message)
    {
        Commit();
        if (from.Count == 0) return;
        var (json, id) = from.Pop();
        to.Push((_saved, _resume.Id));
        Replace(json, id);
        Say(message);
    }

    /// <summary>Switch to another state of the library and save it, staying in the same place on screen.</summary>
    void Replace(string json, string resumeId)
    {
        _saved = json;
        var editing = (ItemPane.IsVisible ? ItemPane.DataContext as Item : null)?.Id;
        double scroll = BlockScroll.VerticalOffset;
        Open(Store.FromJson(json), resumeId);
        if (editing != null)
        {
            if (_db.Items.FirstOrDefault(i => i.Id == editing) is { } item) ItemPane.DataContext = item;
            else ShowLeft(ListPane);
        }
        if (Palette.IsVisible) FillPalette();
        Dispatcher.BeginInvoke(() => BlockScroll.ScrollToVerticalOffset(scroll), DispatcherPriority.Loaded);
        Save(json);
        ShowUndo();
    }

    /// <summary>Does what Claude asked for. A change is one undo step.</summary>
    public JsonObject Answer(string call)
    {
        Commit();
        var reply = Mcp.Call(_saved, call);
        if (reply.Json == null) return reply.Result;
        // Importing and dragging hold on to blocks that are about to be replaced.
        if (OwnedWindows.Count > 0 || Drag.Active) return Mcp.Error("The user is in the middle of something in Resume Blocks. Ask them to finish it, then try again.");
        _undo.Push((_saved, _resume.Id));
        _redo.Clear();
        Replace(reply.Json, _resume.Id);
        Say(reply.Message + ". Ctrl+Z undoes it.");
        return reply.Result;
    }

    void OnClosing(object? s, CancelEventArgs e)
    {
        Commit();
        _prefs.ResumeId = _resume.Id;
        try { _store.SavePrefs(_prefs); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Say(string text)
    {
        Status.Text = text;
        Status.ToolTip = text;
        OpenPdf.Visibility = Visibility.Collapsed;
    }

    /// <summary>After adding, moving or removing blocks.</summary>
    void Changed()
    {
        MarkInUse();
        Obs.Touch();
    }
    void MarkInUse()
    {
        var used = _resume.Sections.SelectMany(s => s.Entries).Select(e => e.ItemId).ToHashSet();
        foreach (var i in _db.Items) i.InUse = used.Contains(i.Id);
    }

    // ---------- preview ----------

    void Draw()
    {
        if (_drawPending) return;
        _drawPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _drawPending = false;
            var pages = LayoutEngine.Build(_db.Contact, _resume);
            Pages.Items.Clear();
            foreach (var p in pages)
                Pages.Items.Add(new Viewbox
                {
                    MaxWidth = 860,
                    Margin = new Thickness(0, 0, 0, 14),
                    Child = new Border
                    {
                        BorderThickness = new Thickness(1),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(50, 0, 0, 0)),
                        Child = new PageView(p)
                    }
                });
            PageCount.Text = pages.Count == 1 ? "1 page" : $"{pages.Count} pages";
            FitButton.IsEnabled = pages.Count > 1;
            foreach (var e in _resume.Sections.SelectMany(s => s.Entries)) e.Raise(nameof(Entry.Count));
        }, DispatcherPriority.Background);
    }

    void OnTemplate(object s, SelectionChangedEventArgs e)
    {
        if (_loading || TemplatePicker.SelectedItem is not ResumeBlocks.Template t || t.Name == _resume.Template) return;
        (_resume.Template, _resume.Size, _resume.Margin) = (t.Name, t.Size, t.Margin);
    }

    void OnFit(object s, RoutedEventArgs e)
    {
        double body = ResumeBlocks.Template.Get(_resume.Template).BodyScale;
        var options =
            from size in ((double[])SizePicker.ItemsSource).Append(_resume.Size).Distinct()
            from margin in ((double[])MarginPicker.ItemsSource).Append(_resume.Margin).Distinct()
            where size <= _resume.Size && margin <= _resume.Margin && size * body >= 9
            orderby (_resume.Size - size) * 2 + (_resume.Margin - margin) * 4
            select (size, margin);
        foreach (var (size, margin) in options)
            if (LayoutEngine.Build(_db.Contact, _resume, size, margin).Count == 1)
            {
                (_resume.Size, _resume.Margin) = (size, margin);
                Say($"Fits at {size} pt with {margin} in margins");
                return;
            }
        Say("Too long for one page at a readable size. Untick some bullets first.");
    }

    // ---------- PDF ----------

    void OnExport(object? s, RoutedEventArgs? e)
    {
        Commit();
        var name = string.Join(" - ", new[] { _db.Contact.Name, _resume.Name }.Where(x => !string.IsNullOrWhiteSpace(x)));
        name = string.Concat((name.Length > 0 ? name : "Resume").Split(Path.GetInvalidFileNameChars()));
        var d = new SaveFileDialog { FileName = name + ".pdf", DefaultExt = ".pdf", Filter = "PDF|*.pdf", Title = "Export PDF" };
        if (Directory.Exists(_prefs.ExportDir)) d.InitialDirectory = _prefs.ExportDir;
        if (d.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(d.FileName, Pdf.Write(LayoutEngine.Build(_db.Contact, _resume), name, _db.Contact.Name));
            _prefs.ExportDir = Path.GetDirectoryName(d.FileName);
            _lastPdf = d.FileName;
            Say("Exported " + Path.GetFileName(d.FileName));
            OpenPdf.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("Couldn't write that file. If it's open in another program, close it and export again.");
        }
    }
    void OnOpenPdf(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_lastPdf!) { UseShellExecute = true }); }
        catch (Win32Exception) { Say("Couldn't open the PDF. It may have been moved."); }
    }

    // ---------- resumes ----------

    void OnPick(object s, SelectionChangedEventArgs e)
    {
        if (_loading || ResumePicker.SelectedItem is not Resume r || r == _resume) return;
        Commit();
        Select(r);
    }
    void AddResume(Resume r, string message) { _db.Resumes.Add(r); Select(r); Changed(); Say(message); }
    void OnNewResume(object s, RoutedEventArgs e) { AddResume(Resume.Blank("New resume"), "Created a new resume"); OnRename(null, null); }
    void OnDuplicate(object s, RoutedEventArgs e)
    {
        Select(_db.Copy(_resume, _resume.Name + " copy"));
        Changed();
        Say($"Copied {_resume.Name[..^5]}");
        OnRename(null, null);
    }
    void OnDeleteResume(object s, RoutedEventArgs e)
    {
        var gone = _resume;
        Commit();
        int at = _db.Resumes.IndexOf(gone);
        if (_db.Resumes.Count == 1) _db.Resumes.Add(Resume.Blank("My resume"));
        _loading = true;
        _db.Resumes.Remove(gone);
        _loading = false;
        Select(_db.Resumes[Math.Min(at, _db.Resumes.Count - 1)]);
        Changed();
        Say($"Deleted {gone.Name}. Ctrl+Z brings it back.");
    }

    // ---------- library ----------

    void ShowLeft(FrameworkElement pane)
    {
        foreach (var p in new FrameworkElement[] { ListPane, ItemPane, ContactPane })
            p.Visibility = p == pane ? Visibility.Visible : Visibility.Collapsed;
        if (pane == ListPane) OnSearch(null, null);
    }
    void OnBack(object? s, RoutedEventArgs? e) => ShowLeft(ListPane);
    void OnEditContact(object s, RoutedEventArgs e) { ShowLeft(ContactPane); FocusSoon(() => ContactName); }
    void Edit(Item item) { ItemPane.DataContext = item; ShowLeft(ItemPane); }

    void OnSearch(object? s, TextChangedEventArgs? e)
    {
        var view = (ListCollectionView)ItemList.ItemsSource;
        var q = Search.Text;
        view.Filter = string.IsNullOrWhiteSpace(q) ? null : o => ((Item)o).Matches(q);
        EmptyLibrary.Visibility = _db.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoMatches.Visibility = _db.Items.Count > 0 && view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    static ContextMenu KindMenu(UIElement at, Action<Kind> pick, string? extra = null)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var k in new[] { Kind.Experience, Kind.Project, Kind.Education, Kind.Skills, Kind.Summary, Kind.Other })
        {
            var m = new MenuItem { Header = extra != null && k == Kind.Other ? extra : extra != null ? Kinds.Plural(k) : k.ToString() };
            m.Click += (_, _) => pick(k);
            menu.Items.Add(m);
        }
        return menu;
    }
    void OnNewItemMenu(object s, RoutedEventArgs e) => KindMenu((UIElement)s, k =>
    {
        var item = new Item { Kind = k, Lines = [new Line()] };
        _db.Items.Add(item);
        Obs.Touch();
        Edit(item);
        FocusSoon(() => ItemTitle);
    }).IsOpen = true;

    void OnDeleteItem(object s, RoutedEventArgs e)
    {
        if (ItemPane.DataContext is not Item item) return;
        Commit();
        int uses = _db.Resumes.Count(r => r.Sections.Any(x => x.Entries.Any(en => en.Item == item)));
        _db.Items.Remove(item);
        _db.Link();
        ShowLeft(ListPane);
        Changed();
        Say($"Deleted {item.Display}" + (uses > 0 ? $" from the library and {uses} {(uses == 1 ? "resume" : "resumes")}" : "") + ". Ctrl+Z brings it back.");
    }

    void OnImport(object s, RoutedEventArgs e) => Import([]);
    void Import(string[] files)
    {
        Commit();
        var w = new ImportWindow(_db, _prefs, _store.PrivateDir, files) { Owner = this };
        if (w.ShowDialog() != true) return;
        _db.Link();
        ShowLeft(ListPane);
        Changed();
        Commit();
        Say(w.Summary!);
    }

    // Library lines
    void OnAddLibraryLine(object s, RoutedEventArgs e) { if (ItemPane.DataContext is Item i) AddLine(i, i.Lines.Count, ""); }
    void AddLine(Item item, int at, string text)
    {
        var line = new Line { Text = text };
        item.Lines.Insert(at, line);
        LinesChanged(item);
        FocusSoon(() => BoxFor(ItemPane, line));
    }
    void LinesChanged(Item item)
    {
        foreach (var e in _db.Resumes.SelectMany(r => r.Sections).SelectMany(x => x.Entries).Where(e => e.Item == item)) e.Sync();
        Obs.Touch();
    }
    void OnDeleteLine(object s, RoutedEventArgs e)
    {
        if (ItemPane.DataContext is not Item item) return;
        Commit();
        item.Lines.Remove((Line)Context(s));
        LinesChanged(item);
    }
    void OnLineKey(object s, KeyEventArgs e)
    {
        if (ItemPane.DataContext is not Item item) return;
        var line = (Line)Context(s);
        int at = item.Lines.IndexOf(line);
        if (e.Key == Key.Enter) { AddLine(item, at + 1, ""); e.Handled = true; }
        else if (e.Key == Key.Back && line.Text.Length == 0 && item.Lines.Count > 1)
        {
            item.Lines.Remove(line);
            LinesChanged(item);
            var near = item.Lines[Math.Max(0, at - 1)];
            FocusSoon(() => BoxFor(ItemPane, near));
            e.Handled = true;
        }
    }
    void OnLinePaste(object s, DataObjectPastingEventArgs e)
    {
        if (ItemPane.DataContext is not Item item || e.DataObject.GetData(DataFormats.UnicodeText) is not string text) return;
        var parts = Regex.Split(text, item.Kind == Kind.Skills ? @"[\r\n,;]+" : @"[\r\n]+")
            .Select(p => Regex.Replace(p, @"^\s*[•▪●◦‣·*–-]\s+", "").Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count < 2) return;
        e.CancelCommand();
        var line = (Line)Context(s);
        int at = item.Lines.IndexOf(line);
        if (line.Text.Trim().Length == 0) { line.Text = parts[0]; parts.RemoveAt(0); }
        foreach (var p in parts) item.Lines.Insert(++at, new Line { Text = p });
        LinesChanged(item);
    }

    // ---------- blocks ----------

    static object Context(object sender) => ((FrameworkElement)sender).DataContext;
    Section SectionOf(Entry e) => _resume.Sections.First(s => s.Entries.Contains(e));
    Entry EntryOf(LineRef l) => _resume.Sections.SelectMany(s => s.Entries).First(e => e.Lines.Contains(l));

    void Use(Item item)
    {
        var section = _resume.Sections.FirstOrDefault(s => s.Kind == item.Kind);
        if (section == null)
        {
            section = new Section { Kind = item.Kind, Title = Kinds.Heading(item.Kind) };
            _resume.Sections.Insert(item.Kind == Kind.Summary ? 0 : _resume.Sections.Count, section);
        }
        section.Entries.Add(Entry.From(item));
        Changed();
    }
    void OnToggleUse(object s, RoutedEventArgs e) => ToggleUse((Item)Context(s));
    void ToggleUse(Item item)
    {
        var section = _resume.Sections.FirstOrDefault(x => x.Entries.Any(en => en.Item == item));
        if (section == null) { Use(item); return; }
        Remove(section, section.Entries.First(en => en.Item == item));
    }
    void Remove(Section section, Entry entry)
    {
        Commit();
        section.Entries.Remove(entry);
        Changed();
        Say($"Took {entry.Item.Display} out of this resume");
    }
    void OnRemoveEntry(object s, RoutedEventArgs e) { var en = (Entry)Context(s); Remove(SectionOf(en), en); }
    void OnEditEntry(object s, RoutedEventArgs e) => Edit(((Entry)Context(s)).Item);
    void OnToggleEntry(object s, RoutedEventArgs e) { var en = (Entry)Context(s); en.Expanded = !en.Expanded; }
    void OnRemoveSection(object s, RoutedEventArgs e)
    {
        Commit();
        var section = (Section)Context(s);
        _resume.Sections.Remove(section);
        Changed();
        Say($"Removed {(section.Title.Length > 0 ? section.Title : "section")}. Its items are still in your library.");
    }
    void OnAddSection(object s, RoutedEventArgs e) => KindMenu((UIElement)s, k =>
    {
        var section = new Section { Kind = k, Title = k == Kind.Other ? "" : Kinds.Heading(k) };
        _resume.Sections.Insert(k == Kind.Summary ? 0 : _resume.Sections.Count, section);
        Changed();
        FocusSoon(() => BoxFor(BlockPane, section));
    }, "Blank section").IsOpen = true;

    void OnAddEntryLine(object s, RoutedEventArgs e)
    {
        var entry = (Entry)Context(s);
        var line = new Line();
        entry.Item.Lines.Add(line);
        LinesChanged(entry.Item);
        var added = entry.Lines.First(r => r.Line == line);
        added.On = true;
        FocusSoon(() => BoxFor(BlockPane, added));
    }
    void OnResetLine(object s, RoutedEventArgs e) => ((LineRef)Context(s)).Override = null;
    void OnUpdateLibrary(object s, RoutedEventArgs e)
    {
        var l = (LineRef)Context(s);
        l.Line!.Text = l.Text; // the reference notices it now matches and drops its override
        Say("Updated the library wording");
    }
    void OnSaveAsNew(object s, RoutedEventArgs e)
    {
        var old = (LineRef)Context(s);
        var entry = EntryOf(old);
        var line = new Line { Text = old.Text };
        entry.Item.Lines.Insert(entry.Item.Lines.IndexOf(old.Line!) + 1, line);
        LinesChanged(entry.Item);
        var added = entry.Lines.First(r => r.Line == line);
        added.On = old.On;
        old.Override = null;
        old.On = false;
        entry.Lines.Move(entry.Lines.IndexOf(added), entry.Lines.IndexOf(old));
        Obs.Touch();
        Say("Saved as a new " + Kinds.LineName(entry.Item.Kind) + " in your library");
    }

    // ---------- dragging ----------

    bool CanDrop(object payload, object target) => (payload, target) switch
    {
        (Section, Resume) => true,
        (Entry or Item, Section) => true,
        (LineRef l, Entry e) => e.Lines.Contains(l),
        (Line l, Item i) => i.Lines.Contains(l),
        _ => false
    };

    static void MoveIn<T>(ObservableCollection<T> list, T item, int index)
    {
        int from = list.IndexOf(item);
        if (index > from) index--;
        if (index != from) list.Move(from, index);
    }

    void Dropped(object payload, object target, int index)
    {
        Commit();
        if (payload is Item item)
        {
            // An item already on this resume moves, keeping its choices and rewording.
            var existing = _resume.Sections.SelectMany(s => s.Entries).FirstOrDefault(e => e.Item == item);
            if (existing == null)
            {
                ((Section)target).Entries.Insert(index, Entry.From(item));
                Changed();
                return;
            }
            payload = existing;
        }
        switch (payload, target)
        {
            case (Section s, Resume r): MoveIn(r.Sections, s, index); break;
            case (LineRef l, Entry e): MoveIn(e.Lines, l, index); break;
            case (Line l, Item i): MoveIn(i.Lines, l, index); break;
            case (Entry e, Section to):
                var from = SectionOf(e);
                if (from == to) MoveIn(to.Entries, e, index);
                else { from.Entries.Remove(e); to.Entries.Insert(index, e); }
                break;
        }
        Changed();
    }

    void Nudged(object payload, int by)
    {
        IList? list = payload switch
        {
            Section => _resume.Sections,
            Entry e => SectionOf(e).Entries,
            LineRef l => EntryOf(l).Lines,
            Line => (ItemPane.DataContext as Item)?.Lines,
            _ => null
        };
        if (list == null) return;
        int from = list.IndexOf(payload), to = from + by;
        if (to >= 0 && to < list.Count) ((dynamic)list).Move(from, to);
        else if (payload is Entry e)
        {
            // Past the edge of a section, carry on into the next one.
            int s = _resume.Sections.IndexOf(SectionOf(e)) + by;
            if (s < 0 || s >= _resume.Sections.Count) return;
            list.Remove(e);
            var next = _resume.Sections[s].Entries;
            next.Insert(by > 0 ? 0 : next.Count, e);
        }
        else return;
        Changed();
        Dispatcher.BeginInvoke(() => Drag.FocusHandle(payload is Line ? ItemPane : BlockPane, payload), DispatcherPriority.Loaded);
    }

    void Clicked(object payload)
    {
        if (payload is Item item) Edit(item);
    }

    // ---------- keyboard ----------

    void OnKey(object s, KeyEventArgs e)
    {
        if (Palette.IsVisible) { OnPaletteKey(e); return; }
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.Escape && !ListPane.IsVisible) { OnBack(null, null); e.Handled = true; }
        else if (ctrl && e.Key == Key.K) { OnOpenPalette(null, null); e.Handled = true; }
        else if (e.Key == Key.F2) { OnRename(null, null); e.Handled = true; }
        else if (e.Key == Key.Enter && ResumeName.IsKeyboardFocused) { ResumePicker.Focus(); e.Handled = true; } // done renaming
        else if (ctrl && e.Key == Key.E) { OnExport(null, null); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { ShowLeft(ListPane); FocusSoon(() => Search); e.Handled = true; }
        else if (ctrl && e.Key == Key.B && Keyboard.FocusedElement is TextBox { DataContext: Line or LineRef } box) { ToggleBold(box); e.Handled = true; }
        else if (ctrl && e.Key is Key.Z or Key.Y)
        {
            // Inside a text box, undo typing first.
            if (Keyboard.FocusedElement is TextBox t && (e.Key == Key.Z ? t.CanUndo : t.CanRedo)) return;
            if (e.Key == Key.Z) OnUndo(null, null); else OnRedo(null, null);
            e.Handled = true;
        }
    }

    static void ToggleBold(TextBox box)
    {
        int at = box.SelectionStart;
        var sel = box.SelectedText;
        if (sel.Trim().Length == 0) return;
        int lead = sel.Length - sel.TrimStart().Length;
        var core = sel.Trim();
        at += lead;
        bool wrapped = at >= 2 && at + core.Length + 2 <= box.Text.Length && box.Text.Substring(at - 2, 2) == "**" && box.Text.Substring(at + core.Length, 2) == "**";
        if (wrapped) { box.Select(at - 2, core.Length + 4); box.SelectedText = core; box.Select(at - 2, core.Length); }
        else if (core.Length > 4 && core.StartsWith("**") && core.EndsWith("**")) { box.Select(at, core.Length); box.SelectedText = core[2..^2]; box.Select(at, core.Length - 4); }
        else { box.Select(at, core.Length); box.SelectedText = "**" + core + "**"; box.Select(at + 2, core.Length); }
    }

    static TextBox? BoxFor(DependencyObject root, object context) =>
        Drag.Descendants(root).OfType<TextBox>().FirstOrDefault(b => b.DataContext == context);
    void FocusSoon(Func<TextBox?> box) => Dispatcher.BeginInvoke(() => { if (box() is { } b) { b.Focus(); b.BringIntoView(); } }, DispatcherPriority.Input);
}
