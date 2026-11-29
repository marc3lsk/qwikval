using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Shape = System.Windows.Shapes.Shape;
using ShapePath = System.Windows.Shapes.Path;
using QwikVal.Core;

namespace QwikVal.UI;

/// <summary>The one text selection of a window (set with <see cref="HighlightText.SelectionProperty"/>, inherited by
/// all <see cref="HighlightText"/>s below it): selecting in one text clears the previous one.</summary>
public sealed class TextSelection
{
    internal HighlightText? Owner { get; private set; }

    /// <summary>The selected text, or null.</summary>
    public string? Text => Owner?.SelectedPart;

    public bool IsEmpty => Text == null;

    public void Clear()
    {
        var h = Owner;
        Owner = null;
        h?.ClearOwnSelection();
    }

    internal void Take(HighlightText h)
    {
        if (Owner != h) Clear();
        Owner = h;
    }

    internal void Release(HighlightText h)
    {
        if (Owner == h) Owner = null;
    }
}

/// <summary>TextBlock that marks the query terms in <see cref="Source"/> (HlFg / HlBg). With <see cref="Selectable"/>,
/// dragging the mouse over it selects part of the text (tracked by the inherited <see cref="TextSelection"/>); a
/// plain click without dragging is left to the row / cell (copy).</summary>
public sealed class HighlightText : TextBlock
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(HighlightText), new PropertyMetadata("", (d, _) =>
        {
            var h = (HighlightText)d;
            h.Selection?.Release(h); // recycled container: the selection belonged to the old value
            h.sel = (0, 0);
            h.Rebuild();
        }));

    public static readonly DependencyProperty SelectableProperty = DependencyProperty.Register(
        nameof(Selectable), typeof(bool), typeof(HighlightText), new PropertyMetadata(false));

    /// <summary>Set once on the window; inherited down the tree, list rows included.</summary>
    public static readonly DependencyProperty SelectionProperty = DependencyProperty.RegisterAttached(
        "Selection", typeof(TextSelection), typeof(HighlightText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetSelection(DependencyObject d, TextSelection? s) => d.SetValue(SelectionProperty, s);
    public static TextSelection? GetSelection(DependencyObject d) => (TextSelection?)d.GetValue(SelectionProperty);

    private TextSelection? Selection => GetSelection(this);

    public bool Selectable
    {
        get => (bool)GetValue(SelectableProperty);
        set => SetValue(SelectableProperty, value);
    }

    private (int Start, int Len) sel;
    private int anchor = -1;

    internal string? SelectedPart => sel.Len > 0 ? (Source ?? "").Substring(sel.Start, sel.Len) : null;

    internal void ClearOwnSelection()
    {
        if (sel.Len == 0) return;
        sel = (0, 0);
        Rebuild();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!Selectable || e.ClickCount != 1) return;
        Selection?.Clear();
        ClearOwnSelection();
        anchor = IndexAt(e.GetPosition(this));
        // select the row ourselves and keep the mouse: the ListBox must not capture it for its own drag selection
        if (ItemsControl.ContainerFromElement(null, this) is ListBoxItem item) item.IsSelected = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (anchor < 0 || !IsMouseCaptured) return;
        int i = IndexAt(e.GetPosition(this));
        var s = (Math.Min(anchor, i), Math.Abs(anchor - i));
        if (s == sel) return;
        sel = s;
        if (sel.Len > 0) Selection?.Take(this);
        else Selection?.Release(this);
        Rebuild();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool dragged = anchor >= 0 && sel.Len > 0;
        anchor = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        base.OnMouseLeftButtonUp(e);
        if (dragged) e.Handled = true; // text was selected: the row must not copy the whole value
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        anchor = -1;
    }

    /// <summary>Caret index (0..length) nearest to a point; the text is a single left-to-right line.</summary>
    private int IndexAt(Point p)
    {
        int len = (Source ?? "").Length;
        int lo = 0, hi = len;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            var a = PointerAt(mid);
            var b = PointerAt(mid + 1);
            if (a == null || b == null) break;
            double center = (a.GetCharacterRect(LogicalDirection.Forward).Left + b.GetCharacterRect(LogicalDirection.Backward).Left) / 2;
            if (p.X > center) lo = mid + 1; else hi = mid;
        }
        return Math.Clamp(lo, 0, len);
    }

    /// <summary>TextPointer before the character at <paramref name="index"/> (runs are tagged with their start index).</summary>
    private TextPointer? PointerAt(int index)
    {
        Run? last = null;
        foreach (var inline in Inlines)
        {
            if (inline is not Run r || r.Tag is not int start) continue;
            if (index < start + r.Text.Length) return r.ContentStart.GetPositionAtOffset(Math.Max(0, index - start));
            last = r;
        }
        return last?.ContentEnd;
    }

    public static readonly DependencyProperty QueryProperty = DependencyProperty.Register(
        nameof(Query), typeof(Query), typeof(HighlightText), new PropertyMetadata(Core.Query.Empty, (d, _) => ((HighlightText)d).Rebuild()));

    public string Source
    {
        get => (string)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public Query Query
    {
        get => (Query)GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    private void Rebuild()
    {
        Inlines.Clear();
        var text = Source ?? "";
        // per character: 0 plain, 1 query match, 2 selected (wins over the match)
        var kind = new byte[text.Length];
        foreach (var (start, len) in (Query ?? Core.Query.Empty).Highlights(text))
            for (int i = start; i < start + len && i < kind.Length; i++) kind[i] = 1;
        for (int i = sel.Start; i < sel.Start + sel.Len && i < kind.Length; i++) kind[i] = 2;
        int pos = 0;
        while (pos < text.Length)
        {
            int end = pos;
            while (end < text.Length && kind[end] == kind[pos]) end++;
            var run = new Run(text[pos..end]) { Tag = pos };
            if (kind[pos] == 1)
            {
                run.SetResourceReference(TextElement.ForegroundProperty, "HlFg");
                run.SetResourceReference(TextElement.BackgroundProperty, "HlBg");
            }
            else if (kind[pos] == 2)
            {
                run.Foreground = Brushes.White;
                run.SetResourceReference(TextElement.BackgroundProperty, "AccentFill");
            }
            Inlines.Add(run);
            pos = end;
        }
    }
}

/// <summary>Vector icons for the top-bar buttons: exactly centered, unlike font glyphs.</summary>
internal static class Icons
{
    public enum Kind { Plus, Gear, System, Sun, Moon }

    public static UIElement Make(Kind kind)
    {
        var g = new Grid { Width = 24, Height = 24, SnapsToDevicePixels = false };
        ShapePath Stroke(string data, double t)
        {
            var p = new ShapePath { Data = Geometry.Parse(data), StrokeThickness = t, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            p.SetResourceReference(Shape.StrokeProperty, "Fg");
            g.Children.Add(p);
            return p;
        }
        ShapePath Fill(Geometry geo)
        {
            var p = new ShapePath { Data = geo };
            p.SetResourceReference(Shape.FillProperty, "Fg");
            g.Children.Add(p);
            return p;
        }
        static string Rays(double r1, double r2)
        {
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4;
                double c = Math.Cos(a), s = Math.Sin(a);
                sb.Append(System.FormattableString.Invariant($"M {12 + c * r1:0.##},{12 + s * r1:0.##} L {12 + c * r2:0.##},{12 + s * r2:0.##} "));
            }
            return sb.ToString();
        }
        switch (kind)
        {
            case Kind.Plus:
                Stroke("M 12,5 L 12,19 M 5,12 L 19,12", 1.8);
                break;
            case Kind.Gear:
                Stroke(Rays(5.5, 8.6), 2.8).StrokeStartLineCap = PenLineCap.Flat;
                Stroke("M 6.4,12 A 5.6,5.6 0 1 1 17.6,12 A 5.6,5.6 0 1 1 6.4,12 Z", 2.0);
                Stroke("M 10,12 A 2,2 0 1 1 14,12 A 2,2 0 1 1 10,12 Z", 1.4);
                break;
            case Kind.System:
                Stroke("M 5,12 A 7,7 0 1 1 19,12 A 7,7 0 1 1 5,12 Z", 1.6);
                Fill(Geometry.Parse("M 12,5 A 7,7 0 0 0 12,19 Z"));
                break;
            case Kind.Sun:
                Fill(new EllipseGeometry(new Point(12, 12), 3.8, 3.8));
                Stroke(Rays(6.2, 8.6), 1.6);
                break;
            case Kind.Moon:
                Fill(new CombinedGeometry(GeometryCombineMode.Exclude,
                    new EllipseGeometry(new Point(12, 12), 7.5, 7.5),
                    new EllipseGeometry(new Point(15.6, 9), 6.2, 6.2)));
                break;
        }
        // drawn on a 24-unit grid, shown at 18 px (buttons are 32 px)
        return new Viewbox { Width = 18, Height = 18, Child = g };
    }
}

/// <summary>One column of a row's value (each is copied on its own).</summary>
public sealed class ColumnVm(RowVm row, int index, string value) : System.ComponentModel.INotifyPropertyChanged
{
    public RowVm Row { get; } = row;
    public int Index { get; } = index;
    /// <summary>The column as stored: this is what gets copied.</summary>
    public string Value { get; } = value;
    /// <summary>Shown text: first line only (values are single-line; old multi-line data is shown shortened).</summary>
    public string Text { get; } = value.Split('\n')[0].TrimEnd('\r');
    public Query Query => Row.Query;
    /// <summary>Drawn as separate cells only when the value has more than one column.</summary>
    public bool IsMulti => Row.Columns.Count > 1;

    private bool active;
    /// <summary>The column that Enter / Ctrl+Enter copies (only set on the selected row).</summary>
    public bool IsActive
    {
        get => active;
        set
        {
            if (active == value) return;
            active = value;
            PropertyChanged?.Invoke(this, new(nameof(IsActive)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>One row of the list.</summary>
public sealed class RowVm
{
    public RowVm(Item item, Query query, long now)
    {
        Item = item;
        Query = query;
        Columns = item.Columns.Select((c, i) => new ColumnVm(this, i, c)).ToList();
        Age = ClipText.Ago(item.Recency, now);
    }

    public Item Item { get; }
    public Query Query { get; }
    public List<ColumnVm> Columns { get; }
    public bool IsMulti => Columns.Count > 1;
    public string Note => Item.Note;
    public bool HasNote => Item.Note.Length > 0;
    public bool IsPinned => Item.Pinned;
    public string Age { get; }
    public string AgeTip => Item.Auto ? "Copied (clipboard history)" : "Saved";
}
