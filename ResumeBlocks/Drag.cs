using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ResumeBlocks;

/// <summary>
/// Block dragging. An element marked Drag.Handle="True" drags its DataContext.
/// An element marked Drag.Zone="True" accepts drops into the ItemsControl it contains
/// that shares its DataContext. The window decides what may go where.
/// </summary>
public static class Drag
{
    public static Func<object, object, bool> CanDrop = (_, _) => false;
    public static Action<object, object, int> Dropped = (_, _, _) => { };
    public static Action<object, int> Nudged = (_, _) => { };
    public static Action<object> Clicked = _ => { };
    public static Func<object, string> Label = _ => "";

    public static Canvas Overlay = null!;
    static Border _line = null!, _ghost = null!;
    static Point _start;
    static object? _payload;
    public static bool Active => _payload != null;

    public static readonly DependencyProperty HandleProperty = DependencyProperty.RegisterAttached(
        "Handle", typeof(bool), typeof(Drag), new PropertyMetadata(false, OnHandle));
    public static bool GetHandle(DependencyObject d) => (bool)d.GetValue(HandleProperty);
    public static void SetHandle(DependencyObject d, bool v) => d.SetValue(HandleProperty, v);

    public static readonly DependencyProperty ZoneProperty = DependencyProperty.RegisterAttached(
        "Zone", typeof(bool), typeof(Drag), new PropertyMetadata(false));
    public static bool GetZone(DependencyObject d) => (bool)d.GetValue(ZoneProperty);
    public static void SetZone(DependencyObject d, bool v) => d.SetValue(ZoneProperty, v);

    public static void Attach(Window window, Canvas overlay)
    {
        Overlay = overlay;
        _line = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Visibility = Visibility.Collapsed };
        _line.SetResourceReference(Border.BackgroundProperty, SystemColors.AccentColorBrushKey);
        var text = new TextBlock { MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White };
        _ghost = new Border { Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(4), Child = text, Visibility = Visibility.Collapsed };
        _ghost.SetResourceReference(Border.BackgroundProperty, SystemColors.AccentColorDark1BrushKey);
        overlay.Children.Add(_line);
        overlay.Children.Add(_ghost);

        // Handled here, on the way down, so text boxes inside blocks never swallow a drag.
        window.AllowDrop = true;
        window.PreviewDragEnter += (_, e) => Over(e);
        window.PreviewDragOver += (_, e) => Over(e);
        window.PreviewDrop += (_, e) =>
        {
            if (_payload == null) return;
            e.Handled = true;
            if (Target(e) is var (zone, list)) Dropped(_payload, zone.DataContext, Position(list, e).index);
        };
        window.DragOver += (_, e) => { if (!e.Handled) { e.Effects = DragDropEffects.None; e.Handled = true; } };
    }

    static void Over(DragEventArgs e)
    {
        if (_payload == null) return;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var p = e.GetPosition(Overlay);
        _ghost.Visibility = Visibility.Visible;
        Canvas.SetLeft(_ghost, p.X + 14);
        Canvas.SetTop(_ghost, p.Y + 10);
        AutoScroll(e);

        if (Target(e) is not var (_, list)) { _line.Visibility = Visibility.Collapsed; return; }
        var at = list.TranslatePoint(new Point(0, Position(list, e).y), Overlay);
        _line.Width = Math.Max(20, list.ActualWidth);
        Canvas.SetLeft(_line, at.X);
        Canvas.SetTop(_line, at.Y - 1.5);
        _line.Visibility = Visibility.Visible;
        e.Effects = DragDropEffects.Move;
    }

    static DependencyObject? Parent(DependencyObject d) => d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    /// <summary>The innermost zone under the pointer that accepts what is being dragged.</summary>
    static (FrameworkElement zone, ItemsControl list)? Target(DragEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = Parent(d))
            if (d is FrameworkElement zone && GetZone(zone) && CanDrop(_payload!, zone.DataContext) && Find(zone) is { } list)
                return (zone, list);
        return null;
    }
    // ---------- source ----------

    static void OnHandle(DependencyObject d, DependencyPropertyChangedEventArgs args)
    {
        if (d is not FrameworkElement el || args.NewValue is not true) return;
        bool down = false;
        el.MouseLeftButtonDown += (_, e) =>
        {
            _start = e.GetPosition(null);
            down = true;
            el.Focus();
            el.CaptureMouse();
            e.Handled = true;
        };
        el.MouseMove += (_, e) =>
        {
            if (!down || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(null) - _start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            down = false;
            el.ReleaseMouseCapture();
            Run(el);
        };
        el.MouseLeftButtonUp += (_, e) =>
        {
            if (!down) return;
            down = false;
            el.ReleaseMouseCapture();
            e.Handled = true;
            Clicked(el.DataContext);
        };
        el.KeyDown += (_, e) =>
        {
            if (e.OriginalSource != el) return;
            if (e.Key is Key.Up or Key.Down) { Nudged(el.DataContext, e.Key == Key.Up ? -1 : 1); e.Handled = true; }
            else if (e.Key is Key.Enter or Key.Space) { Clicked(el.DataContext); e.Handled = true; }
        };
    }

    static void Run(FrameworkElement el)
    {
        _payload = el.DataContext;
        ((TextBlock)_ghost.Child).Text = Label(_payload);
        var block = Container(el);
        if (block != null) block.Opacity = .4;
        try { DragDrop.DoDragDrop(el, new DataObject("ResumeBlock", "block"), DragDropEffects.Move); }
        finally
        {
            if (block != null) block.Opacity = 1;
            _payload = null;
            _line.Visibility = _ghost.Visibility = Visibility.Collapsed;
        }
    }

    // ---------- target ----------

    static (int index, double y) Position(ItemsControl list, DragEventArgs e)
    {
        double mouse = e.GetPosition(list).Y, last = 0;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            double top = c.TranslatePoint(default, list).Y;
            if (mouse < top + c.ActualHeight / 2) return (i, top);
            last = top + c.ActualHeight;
        }
        return (list.Items.Count, last);
    }

    static void AutoScroll(DragEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = Parent(d))
            if (d is ScrollViewer { ScrollableHeight: > 0 } sv)
            {
                double y = e.GetPosition(sv).Y;
                if (y < 40) sv.ScrollToVerticalOffset(sv.VerticalOffset - 10);
                else if (y > sv.ActualHeight - 40) sv.ScrollToVerticalOffset(sv.VerticalOffset + 10);
                return;
            }
    }

    // ---------- tree helpers ----------

    static ContentPresenter? Container(DependencyObject? d)
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ContentPresenter cp && ItemsControl.ItemsControlFromItemContainer(cp) != null) return cp;
        return null;
    }

    static ItemsControl? Find(FrameworkElement zone) =>
        Descendants(zone).OfType<ItemsControl>().FirstOrDefault(i => i is not ComboBox && i.ItemsSource != null && i.DataContext == zone.DataContext);

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    public static void FocusHandle(DependencyObject root, object payload) =>
        Descendants(root).OfType<FrameworkElement>().FirstOrDefault(f => GetHandle(f) && f.DataContext == payload)?.Focus();
}
