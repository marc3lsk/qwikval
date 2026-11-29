using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QwikVal.UI;

/// <summary>One column box of the edit dialog.</summary>
public sealed class EditColumn(string text) : INotifyPropertyChanged
{
    public string Text { get; set; } = text;

    private bool canRemove;
    /// <summary>The × is shown only while there are at least two columns.</summary>
    public bool CanRemove
    {
        get => canRemove;
        set
        {
            if (canRemove == value) return;
            canRemove = value;
            PropertyChanged?.Invoke(this, new(nameof(CanRemove)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>New / edit value dialog: one box per column (usually one) + optional note.</summary>
public partial class EditWindow : Window
{
    private readonly ObservableCollection<EditColumn> columns = [];

    /// <summary>The column boxes (UI tests fill them instead of typing).</summary>
    internal ObservableCollection<EditColumn> Columns => columns;

    /// <summary>The columns joined with a tab (<see cref="Core.Store.Update"/> turns them back into columns).</summary>
    public string Value => string.Join('\t', columns.Select(c => c.Text.Trim()).Where(t => t.Length > 0));
    public string Note => NoteBox.Text;

    /// <param name="value">a tab separates columns</param>
    public EditWindow(string value, string note, bool isNew, bool fromHotkey)
    {
        InitializeComponent();
        Title = isNew ? "New value" : "Edit value";
        foreach (var c in value.Split('\t')) columns.Add(new EditColumn(c));
        columns.CollectionChanged += (_, _) => UpdateColumns();
        ColumnsList.ItemsSource = columns;
        UpdateColumns();
        NoteBox.Text = note;
        if (fromHotkey) FromHotkeyHint.Visibility = Visibility.Visible;
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        // new value without text: start in the value box; otherwise name it
        Loaded += (_, _) =>
        {
            if (isNew && value.Length == 0) FocusColumn(columns[0]);
            else
            {
                NoteBox.Focus();
                NoteBox.SelectAll();
            }
        };
    }

    private void UpdateColumns()
    {
        ValueLabel.Text = columns.Count > 1 ? $"Value – {columns.Count} columns (each copied on its own)" : "Value";
        foreach (var c in columns) c.CanRemove = columns.Count > 1;
    }

    /// <summary>Focuses the box of a column once its row is generated.</summary>
    private void FocusColumn(EditColumn c) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (ColumnsList.ItemContainerGenerator.ContainerFromItem(c) is DependencyObject row && FindBox(row) is { } box)
        {
            box.Focus();
            box.SelectAll();
        }
    });

    private static TextBox? FindBox(DependencyObject d)
    {
        if (d is TextBox t) return t;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindBox(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private void AddColumn_Click(object sender, RoutedEventArgs e)
    {
        var c = new EditColumn("");
        columns.Add(c);
        FocusColumn(c);
    }

    private void RemoveColumn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is EditColumn c && columns.Count > 1) columns.Remove(c);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
