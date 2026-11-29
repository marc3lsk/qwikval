using System.Windows;
using System.Windows.Controls;

namespace QwikVal.UI;

/// <summary>New / edit value dialog: one box per column (usually one) + optional note.</summary>
public partial class EditWindow : Window
{
    private readonly List<TextBox> boxes = [];

    /// <summary>The columns joined with a tab (<see cref="Core.Item.SplitTabs"/> turns them back into columns).</summary>
    public string Value => string.Join('\t', boxes.Select(b => b.Text.Trim()).Where(t => t.Length > 0));
    public string Note => NoteBox.Text;

    /// <param name="value">a tab separates columns</param>
    public EditWindow(string value, string note, bool isNew, bool fromHotkey)
    {
        InitializeComponent();
        Title = isNew ? "New value" : "Edit value";
        foreach (var c in value.Split('\t')) AddBox(c);
        NoteBox.Text = note;
        if (fromHotkey) FromHotkeyHint.Visibility = Visibility.Visible;
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        Loaded += (_, _) =>
        {
            // new value without text: start in the value box; otherwise name it
            var box = isNew && value.Length == 0 ? boxes[0] : NoteBox;
            box.Focus();
            box.SelectAll();
        };
    }

    private TextBox AddBox(string text)
    {
        var box = new TextBox { Text = text, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Height = 30 };
        var remove = new Button { Content = "×", Style = (Style)FindResource("SmallButton"), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove this column" };
        var row = new DockPanel { Margin = new Thickness(0, boxes.Count == 0 ? 0 : 6, 0, 0) };
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);
        row.Children.Add(box);
        remove.Click += (_, _) =>
        {
            if (boxes.Count == 1)
            {
                box.Clear();
                return;
            }
            boxes.Remove(box);
            ColumnsPanel.Children.Remove(row);
            if (ColumnsPanel.Children.Count > 0) ((FrameworkElement)ColumnsPanel.Children[0]).Margin = new Thickness(0);
            UpdateLabel();
        };
        boxes.Add(box);
        ColumnsPanel.Children.Add(row);
        UpdateLabel();
        return box;
    }

    private void UpdateLabel()
    {
        ValueLabel.Text = boxes.Count > 1 ? $"Value – {boxes.Count} columns (each copied on its own)" : "Value";
        foreach (var r in ColumnsPanel.Children.OfType<DockPanel>())
            r.Children[0].Visibility = boxes.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddColumn_Click(object sender, RoutedEventArgs e) => AddBox("").Focus();

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
