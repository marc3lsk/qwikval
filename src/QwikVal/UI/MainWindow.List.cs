using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QwikVal.Core;
using QwikVal.Native;

namespace QwikVal.UI;

/// <summary>The launcher window, this part: the list of values, the keys, row / cell / menu actions, the edit dialog
/// and the save hotkey.</summary>
public partial class MainWindow
{
    internal enum Act { Copy, CopyAll, Paste, Edit, Pin, Delete }

    private List<RowVm> rows = [];
    private readonly ColumnCursor col = new();
    private RowVm? activeRow;
    private readonly TextSelection selection = new();

    // ------------------------------------------------------------------ list

    private void Refresh(bool keepSelection)
    {
        selection.Clear();
        var selected = keepSelection ? (List.SelectedItem as RowVm)?.Item : null;
        var q = Query.Parse(Search.Text);
        long now = Store.Now();
        rows = Store.Search(q).Select(it => new RowVm(it, q, now)).ToList();
        List.ItemsSource = rows;
        if (rows.Count > 0) Select(selected == null ? 0 : Math.Max(0, rows.FindIndex(r => r.Item == selected)));
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0)
        {
            EmptyTitle.Text = q.IsEmpty ? "No values yet." : "No match.";
            EmptyText.Text = q.IsEmpty
                ? "Copy any single-line text anywhere – it is remembered automatically.\n" +
                  $"{Store.HotkeySave} saves the clipboard text with a note, + adds a value by hand.\n" +
                  $"{Store.HotkeyShow} shows this window from anywhere."
                : "";
        }
        UpdateActiveColumn();
        UpdateStatus();
    }

    private void Select(int index)
    {
        if (rows.Count == 0) return;
        List.SelectedIndex = Math.Clamp(index, 0, rows.Count - 1);
        List.ScrollIntoView(List.SelectedItem);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Refresh(false);

    /// <summary>Marks the active column of the selected row (the frame drawn around that cell).</summary>
    private void UpdateActiveColumn()
    {
        if (activeRow != null)
            foreach (var c in activeRow.Columns) c.IsActive = false;
        activeRow = List.SelectedItem as RowVm;
        if (activeRow != null) activeRow.Columns[col.For(activeRow.Columns.Count)].IsActive = true;
    }

    /// <summary>Moves the active column of the selected row. False when it has a single column (key not used).</summary>
    private bool MoveCol(int delta)
    {
        if (List.SelectedItem is not RowVm cur || !col.Move(delta, cur.Columns.Count)) return false;
        UpdateActiveColumn();
        return true;
    }

    // ------------------------------------------------------------------ keys

    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (dialogs > 0) return;
        e.Handled = HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
    }

    /// <summary>The window's keys (the search box has the focus). True = used; false = left to the search box.</summary>
    internal bool HandleKey(Key key, ModifierKeys mods)
    {
        RowVm? cur = List.SelectedItem as RowVm;
        bool caretFree = Search.SelectionLength == 0;
        bool handled = true;
        switch (key)
        {
            case Key.Down when mods == ModifierKeys.None: Select(List.SelectedIndex + 1); break;
            case Key.Up when mods == ModifierKeys.None: Select(List.SelectedIndex - 1); break;
            case Key.PageDown when mods == ModifierKeys.None: Select(List.SelectedIndex + 8); break;
            case Key.PageUp when mods == ModifierKeys.None: Select(List.SelectedIndex - 8); break;
            case Key.Enter when mods == ModifierKeys.Control: Do(Act.Paste, cur); break;
            case Key.Enter when mods == ModifierKeys.None: Do(Act.Copy, cur); break;
            case Key.Delete when mods == ModifierKeys.Shift: Do(Act.Delete, cur); break;
            case Key.F2 when mods == ModifierKeys.None: Do(Act.Edit, cur); break;
            case Key.P when mods == ModifierKeys.Control: Do(Act.Pin, cur); break;
            case Key.N when mods == ModifierKeys.Control: NewValue(); break;
            case Key.OemComma when mods == ModifierKeys.Control: OpenSettings(); break;
            // text selected in a value (mouse drag) and none in the search box: copy just that part, stay open
            case Key.C when mods == ModifierKeys.Control && caretFree && selection.Text is { } part:
                status.Toast(host.SetClipboard(part) ? $"Copied \"{StatusBar.Short(part)}\"" : "Clipboard is busy – try again");
                break;
            // columns: Tab / Shift+Tab always (the search box keeps the focus). → moves to the next column when the
            // caret is at the end of the search text; ← goes back while a later column is active (with the caret at
            // the end, where → left it, or at the start) – in the first column it moves the caret again.
            case Key.Tab when mods == ModifierKeys.None: MoveCol(1); break;
            case Key.Tab when mods == ModifierKeys.Shift: MoveCol(-1); break;
            case Key.Right when mods == ModifierKeys.None && caretFree && Search.CaretIndex == Search.Text.Length:
                handled = MoveCol(1);
                break;
            case Key.Left when mods == ModifierKeys.None && caretFree && cur != null && col.For(cur.Columns.Count) > 0
                               && (Search.CaretIndex == Search.Text.Length || Search.CaretIndex == 0):
                handled = MoveCol(-1);
                break;
            case Key.Escape:
                if (!selection.IsEmpty) selection.Clear();
                else if (Search.Text.Length > 0) Search.Text = "";
                else HideMain(true);
                break;
            default: handled = false; break;
        }
        return handled;
    }

    // ------------------------------------------------------------------ actions

    /// <summary>column: the column Copy / Paste takes (null = the active one).</summary>
    internal void Do(Act act, RowVm? row, int? column = null)
    {
        if (row == null) return;
        var it = row.Item;
        switch (act)
        {
            case Act.Copy:
            case Act.CopyAll:
            case Act.Paste:
                var text = act == Act.CopyAll ? it.Value : row.Columns[column ?? col.For(row.Columns.Count)].Value;
                Store.MarkUsed(it);
                SaveStore();
                if (!host.SetClipboard(text))
                {
                    status.Toast("Clipboard is busy – try again");
                    break;
                }
                HideMain(true);
                if (act == Act.Paste) host.SendPaste();
                break;
            case Act.Edit:
                OpenEdit(it, false);
                break;
            case Act.Pin:
                it.Pinned = !it.Pinned;
                SaveStore();
                Refresh(true);
                break;
            case Act.Delete:
                if (Store.Remove(it) is not { } removed) return;
                int pos = rows.IndexOf(row);
                SaveStore();
                Refresh(false);
                Select(pos);
                status.Toast($"Deleted \"{StatusBar.Short(it.Note.Length > 0 ? it.Note : it.Columns[0])}\"", 8, removed);
                break;
        }
    }

    private static RowVm? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as RowVm;

    private void Row_Click(object sender, MouseButtonEventArgs e) => Do(Act.Copy, RowOf(sender));

    /// <summary>Click on one column: copy just that column.</summary>
    private void Cell_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ColumnVm c) return;
        e.Handled = true; // not the whole row
        col.Set(c.Index);
        Do(Act.Copy, c.Row, c.Index);
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => Do(Act.Delete, RowOf(sender));
    private void Menu_Copy(object sender, RoutedEventArgs e) => Do(Act.Copy, RowOf(sender));
    private void Menu_CopyAll(object sender, RoutedEventArgs e) => Do(Act.CopyAll, RowOf(sender));
    private void Menu_Paste(object sender, RoutedEventArgs e) => Do(Act.Paste, RowOf(sender));
    private void Menu_Edit(object sender, RoutedEventArgs e) => Do(Act.Edit, RowOf(sender));
    private void Menu_Pin(object sender, RoutedEventArgs e) => Do(Act.Pin, RowOf(sender));
    private void Menu_Delete(object sender, RoutedEventArgs e) => Do(Act.Delete, RowOf(sender));

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (status.Undo is not { } u) return;
        Store.Restore(u);
        SaveStore();
        status.Clear();
        Refresh(false);
    }

    // ------------------------------------------------------------------ values

    private void Add_Click(object sender, RoutedEventArgs e) => NewValue();

    private void NewValue() => OpenEdit(null, false, ClipText.SingleLine(host.GetClipboard()) ?? "");

    /// <summary>Edit dialog for an item (null = new value). fromHotkey: opened by the save hotkey, closing hides the window.</summary>
    private void OpenEdit(Item? item, bool fromHotkey, string prefill = "")
    {
        dialogs++;
        var dlg = new EditWindow(item?.Value ?? prefill, item?.Note ?? "", item == null, fromHotkey) { Owner = this };
        bool ok = host.ShowDialog(dlg) == true;
        dialogs--;
        if (ok)
        {
            var result = Store.Update(item, dlg.Value, dlg.Note);
            SaveStore();
            Refresh(true);
            if (result != null) Select(rows.FindIndex(r => r.Item == result));
        }
        if (fromHotkey) HideMain(true);
        else host.BringToFront(this, Search);
    }

    internal void SaveClipboardHotkey()
    {
        var text = host.GetClipboard();
        var v = ClipText.SingleLine(text);
        if (v == null)
        {
            ShowMain();
            status.Toast(string.IsNullOrWhiteSpace(text) ? "Clipboard has no text – nothing saved" : "Only single-line text can be saved");
            return;
        }
        var item = Store.AddValue(v);
        SaveStore();
        if (Store.NoteOnSave)
        {
            ShowMain();
            OpenEdit(item, true);
        }
        else
        {
            if (IsVisible) Refresh(true);
            status.Toast("Value saved");
        }
    }
}
