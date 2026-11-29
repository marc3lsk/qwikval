using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QwikVal.Core;
using QwikVal.Native;

namespace QwikVal.UI;

/// <summary>The launcher window: search box + list of values, plus everything that runs while it is hidden
/// (global hotkeys, clipboard history, tray icon) via its message hook. Closing only hides it.</summary>
public partial class MainWindow : Window
{
    private enum Act { Copy, Paste, Edit, Pin, Delete }

    public Store Store { get; }
    internal Hotkeys Hotkeys { get; private set; } = null!;

    private IntPtr hwnd;
    private Tray? tray;
    private List<RowVm> rows = [];
    /// <summary>Active column (Tab / Shift+Tab, click): kept while moving between rows, clamped per row.</summary>
    private int col;
    private RowVm? activeRow;
    private DateTime blurGrace = DateTime.MinValue;
    private int dialogs; // open modal dialogs (edit)
    private SettingsWindow? settings;
    private (int Index, Item Item)? undo;
    private bool quitting;
    private readonly DispatcherTimer toastTimer = new();
    private readonly DispatcherTimer clipTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };

    public MainWindow(Store store)
    {
        Store = store;
        InitializeComponent();
        Title = SingleInstance.Title;
        AddButton.Content = Icons.Make(Icons.Kind.Plus);
        SettingsButton.Content = Icons.Make(Icons.Kind.Gear);
        UpdateThemeButton();
        PreviewKeyDown += OnKeys;
        List.SelectionChanged += (_, _) => UpdateActiveColumn();
        Deactivated += OnDeactivated;
        Closing += (_, e) =>
        {
            if (quitting) return;
            e.Cancel = true; // the close button only hides: qwikval keeps running in the tray
            HideMain(false);
        };
        toastTimer.Tick += (_, _) => ClearToast();
        clipTimer.Tick += (_, _) =>
        {
            clipTimer.Stop();
            CaptureClipboard();
        };
        SourceInitialized += (_, _) => Init();
    }

    /// <summary>Runs once the native handle exists (Program calls EnsureHandle before the window is ever shown).</summary>
    private void Init()
    {
        hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        Theme.TitleBar(this);
        Hotkeys = new Hotkeys(hwnd);
        Hotkeys.Register(Store.HotkeyShow, Store.HotkeySave);
        tray = new Tray(hwnd);
        tray.Menu.Add(("Show qwikval", ShowMain));
        tray.Menu.Add(("Settings…", () => { ShowMain(); OpenSettings(); }));
        tray.Menu.Add((null, null));
        tray.Menu.Add(("Quit", Quit));
        tray.LeftClick += () => { if (IsVisible) HideMain(false); else ShowMain(); };
        Win32.AddClipboardFormatListener(hwnd);
        if (Store.TrimHistory()) SaveStore();
        Refresh(false);
    }

    private IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY)
        {
            int id = w.ToInt32();
            // never run nested message loops (dialogs) inside the hook
            Dispatcher.BeginInvoke(() =>
            {
                if (id == Hotkeys.ShowId)
                {
                    if (IsVisible && IsActive) HideMain(true);
                    else ShowMain();
                }
                else if (id == Hotkeys.SaveId) SaveClipboardHotkey();
            });
            handled = true;
        }
        else if (msg == Win32.WM_CLIPBOARDUPDATE)
        {
            if (Store.CaptureClipboard && ClipboardAccess.Seq() != ClipboardAccess.OwnSeq)
            {
                clipTimer.Stop();
                clipTimer.Start(); // let the owner finish writing all formats
            }
        }
        else if (msg == SingleInstance.ShowMessage)
        {
            Dispatcher.BeginInvoke(ShowMain);
            handled = true;
        }
        else if (tray != null && tray.HandleMessage(msg, l))
        {
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ show / hide

    public void ShowMain()
    {
        WindowFocus.RememberPrevious(hwnd);
        if (!IsVisible) WindowFocus.MoveToCursorMonitor(hwnd);
        Search.Text = "";
        Refresh(false);
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        WindowFocus.ForceForeground(hwnd);
        Search.Focus();
        Keyboard.Focus(Search);
        blurGrace = DateTime.Now.AddMilliseconds(400);
    }

    /// <summary>restorePrev: give the focus back to the window that was active before (needed for Ctrl+Enter paste).</summary>
    public void HideMain(bool restorePrev)
    {
        settings?.Close();
        Search.Text = "";
        Hide();
        if (restorePrev) WindowFocus.RestorePrevious();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (Store.HideOnBlur && dialogs == 0 && settings == null && DateTime.Now > blurGrace && IsVisible) HideMain(false);
    }

    public void Quit()
    {
        quitting = true;
        tray?.Dispose();
        Hotkeys.UnregisterAll();
        Win32.RemoveClipboardFormatListener(hwnd);
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------ list

    private void Refresh(bool keepSelection)
    {
        HighlightText.ClearSelection();
        var selected = keepSelection ? (List.SelectedItem as RowVm)?.Item : null;
        var q = Query.Parse(Search.Text);
        long now = Store.Now();
        rows = Store.Search(q).Select(it => new RowVm(it, q, now)).ToList();
        List.ItemsSource = rows;
        int idx = selected == null ? 0 : Math.Max(0, rows.FindIndex(r => r.Item == selected));
        if (rows.Count > 0)
        {
            List.SelectedIndex = idx;
            List.ScrollIntoView(rows[idx]);
        }
        if (rows.Count == 0)
        {
            Empty.Visibility = Visibility.Visible;
            if (!q.IsEmpty)
            {
                EmptyTitle.Text = "No match.";
                EmptyText.Text = "";
            }
            else
            {
                EmptyTitle.Text = "No values yet.";
                EmptyText.Text = "Copy any single-line text anywhere – it is remembered automatically.\n" +
                                 $"{Store.HotkeySave} saves the clipboard text with a note, + adds a value by hand.\n" +
                                 $"{Store.HotkeyShow} shows this window from anywhere.";
            }
        }
        else Empty.Visibility = Visibility.Collapsed;
        UpdateActiveColumn();
        UpdateStatus();
    }

    private static int ColOf(RowVm row, int c) => Math.Clamp(c, 0, row.Columns.Count - 1);

    /// <summary>Marks the active column of the selected row (the frame drawn around that cell).</summary>
    private void UpdateActiveColumn()
    {
        if (activeRow != null)
            foreach (var c in activeRow.Columns) c.IsActive = false;
        activeRow = List.SelectedItem as RowVm;
        if (activeRow != null) activeRow.Columns[ColOf(activeRow, col)].IsActive = true;
    }

    /// <summary>Moves the active column of the selected row. False when it has a single column.</summary>
    private bool MoveCol(int delta)
    {
        if (List.SelectedItem is not RowVm cur || cur.Columns.Count < 2) return false;
        col = ColOf(cur, ColOf(cur, col) + delta);
        UpdateActiveColumn();
        return true;
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Refresh(false);

    private void Move(int delta)
    {
        if (rows.Count == 0) return;
        int i = Math.Clamp(List.SelectedIndex + delta, 0, rows.Count - 1);
        List.SelectedIndex = i;
        List.ScrollIntoView(rows[i]);
    }

    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (dialogs > 0) return;
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        RowVm? cur = List.SelectedItem as RowVm;
        bool handled = true;
        switch (key)
        {
            case Key.Down when mods == ModifierKeys.None: Move(1); break;
            case Key.Up when mods == ModifierKeys.None: Move(-1); break;
            case Key.PageDown when mods == ModifierKeys.None: Move(8); break;
            case Key.PageUp when mods == ModifierKeys.None: Move(-8); break;
            case Key.Enter when mods == ModifierKeys.Control: Do(Act.Paste, cur); break;
            case Key.Enter when mods == ModifierKeys.None: Do(Act.Copy, cur); break;
            case Key.Delete when mods == ModifierKeys.Shift: Do(Act.Delete, cur); break;
            case Key.F2 when mods == ModifierKeys.None: Do(Act.Edit, cur); break;
            case Key.P when mods == ModifierKeys.Control: Do(Act.Pin, cur); break;
            case Key.N when mods == ModifierKeys.Control: NewValue(); break;
            case Key.OemComma when mods == ModifierKeys.Control: OpenSettings(); break;
            // text selected in a value (mouse drag) and none in the search box: copy just that part, stay open
            case Key.C when mods == ModifierKeys.Control && Search.SelectionLength == 0 && HighlightText.SelectedText is { } part:
                if (ClipboardAccess.SetText(part)) Toast($"Copied \"{(part.Length > 40 ? part[..40] + "…" : part)}\"");
                else Toast("Clipboard is busy – try again");
                break;
            // columns: Tab / Shift+Tab always (the search box keeps the focus); ← → only where the caret cannot move
            case Key.Tab when mods == ModifierKeys.None: MoveCol(1); break;
            case Key.Tab when mods == ModifierKeys.Shift: MoveCol(-1); break;
            case Key.Right when mods == ModifierKeys.None && Search.SelectionLength == 0 && Search.CaretIndex == Search.Text.Length:
                handled = MoveCol(1);
                break;
            case Key.Left when mods == ModifierKeys.None && Search.SelectionLength == 0 && Search.CaretIndex == 0:
                handled = MoveCol(-1);
                break;
            case Key.Escape:
                if (HighlightText.Selected != null) HighlightText.ClearSelection();
                else if (Search.Text.Length > 0) Search.Text = "";
                else HideMain(true);
                break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    /// <summary>column: which column Copy / Paste takes (null = the active one, -1 = all, tab-separated).</summary>
    private void Do(Act act, RowVm? row, int? column = null)
    {
        if (row == null) return;
        var it = row.Item;
        switch (act)
        {
            case Act.Copy:
            case Act.Paste:
                Store.MarkUsed(it);
                SaveStore();
                var text = column == -1 ? it.Value : row.Columns[ColOf(row, column ?? col)].Text;
                if (ClipboardAccess.SetText(text))
                {
                    HideMain(true);
                    if (act == Act.Paste) WindowFocus.SendPaste();
                }
                else Toast("Clipboard is busy – try again");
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
                int idx = Store.Items.IndexOf(it);
                if (idx < 0) return;
                int pos = rows.IndexOf(row);
                Store.Items.RemoveAt(idx);
                SaveStore();
                undo = (idx, it);
                var label = it.Note.Length > 0 ? it.Note : it.Cols[0];
                Toast($"Deleted \"{(label.Length > 40 ? label[..40] + "…" : label)}\"", 8, withUndo: true);
                Refresh(false);
                if (rows.Count > 0)
                {
                    List.SelectedIndex = Math.Min(pos, rows.Count - 1);
                    List.ScrollIntoView(List.SelectedItem);
                }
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
        col = c.Index;
        Do(Act.Copy, c.Row, c.Index);
    }

    private void Menu_CopyAll(object sender, RoutedEventArgs e) => Do(Act.Copy, RowOf(sender), -1);
    private void Delete_Click(object sender, RoutedEventArgs e) => Do(Act.Delete, RowOf(sender));
    private void Menu_Copy(object sender, RoutedEventArgs e) => Do(Act.Copy, RowOf(sender));
    private void Menu_Paste(object sender, RoutedEventArgs e) => Do(Act.Paste, RowOf(sender));
    private void Menu_Edit(object sender, RoutedEventArgs e) => Do(Act.Edit, RowOf(sender));
    private void Menu_Pin(object sender, RoutedEventArgs e) => Do(Act.Pin, RowOf(sender));
    private void Menu_Delete(object sender, RoutedEventArgs e) => Do(Act.Delete, RowOf(sender));

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (undo is { } u)
        {
            Store.Items.Insert(Math.Min(u.Index, Store.Items.Count), u.Item);
            SaveStore();
            undo = null;
            ClearToast();
            Refresh(false);
        }
    }

    // ------------------------------------------------------------------ values

    private void Add_Click(object sender, RoutedEventArgs e) => NewValue();

    private void NewValue() => OpenEdit(null, false, ClipText.SingleLine(ClipboardAccess.GetText()) ?? "");

    /// <summary>Edit dialog for an item (null = new value). fromHotkey: opened by the save hotkey, closing hides the window.</summary>
    private void OpenEdit(Item? item, bool fromHotkey, string prefill = "")
    {
        dialogs++;
        var dlg = new EditWindow(item?.Value ?? prefill, item?.Note ?? "", item == null, fromHotkey) { Owner = this };
        bool ok = dlg.ShowDialog() == true;
        dialogs--;
        if (ok)
        {
            var value = dlg.Value.Trim();
            var note = dlg.Note.Trim();
            if (value.Length == 0)
            {
                if (item != null) Store.Items.Remove(item);
            }
            else if (item != null)
            {
                item.Value = value;
                item.Columns = null;
                item.SplitTabs();
                item.Note = note;
            }
            else
            {
                var i = Store.AddValue(value, note);
                Store.Items[i].Note = note;
            }
            SaveStore();
            Refresh(true);
        }
        if (fromHotkey) HideMain(true);
        else
        {
            Activate();
            Search.Focus();
        }
    }

    private void SaveClipboardHotkey()
    {
        var text = ClipboardAccess.GetText();
        var v = ClipText.SingleLine(text);
        if (v == null)
        {
            ShowMain();
            Toast(string.IsNullOrWhiteSpace(text) ? "Clipboard has no text – nothing saved" : "Only single-line text can be saved");
            return;
        }
        var i = Store.AddValue(v, "");
        SaveStore();
        if (Store.NoteOnSave)
        {
            ShowMain();
            OpenEdit(Store.Items[i], true);
        }
        else
        {
            if (IsVisible) Refresh(true);
            Toast("Value saved");
        }
    }

    /// <summary>Clipboard history: called 60 ms after WM_CLIPBOARDUPDATE (not for qwikval's own copies).</summary>
    private void CaptureClipboard()
    {
        if (!Store.CaptureClipboard || ClipboardAccess.IsPrivate(hwnd)) return;
        var v = ClipText.SingleLine(ClipboardAccess.GetText());
        if (v == null) return;
        Store.AddAuto(v);
        Store.TrimHistory();
        SaveStore();
        if (IsVisible) Refresh(true);
    }

    public void SaveStore()
    {
        try
        {
            Store.Save();
        }
        catch (Exception e)
        {
            Toast($"Saving failed: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ status, theme, settings

    private string? toast;

    private void Toast(string text, int seconds = 4, bool withUndo = false)
    {
        toast = text;
        if (!withUndo) undo = null;
        UndoButton.Visibility = withUndo ? Visibility.Visible : Visibility.Collapsed;
        toastTimer.Stop();
        toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        toastTimer.Start();
        UpdateStatus();
    }

    private void ClearToast()
    {
        toastTimer.Stop();
        toast = null;
        UndoButton.Visibility = Visibility.Collapsed;
        UpdateStatus();
    }

    public void UpdateStatus()
    {
        if (toast != null)
        {
            Status.Text = toast;
            Status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        }
        else if (Hotkeys?.Errors.FirstOrDefault(e => e != null) is { } err)
        {
            Status.Text = err + " – fix it in Settings";
            Status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFg");
        }
        else
        {
            Status.Text = $"{rows.Count} values";
            Status.SetResourceReference(TextBlock.ForegroundProperty, "WeakFg");
        }
    }

    public void ApplyHotkeys(string show, string save)
    {
        Store.HotkeyShow = show.Trim();
        Store.HotkeySave = save.Trim();
        Hotkeys.Register(Store.HotkeyShow, Store.HotkeySave);
        SaveStore();
        UpdateStatus();
    }

    public void SetTheme(ThemeChoice t)
    {
        Store.Theme = t;
        SaveStore();
        Theme.Apply(t);
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        ThemeButton.Content = Icons.Make(Store.Theme switch
        {
            ThemeChoice.Light => Icons.Kind.Sun,
            ThemeChoice.Dark => Icons.Kind.Moon,
            _ => Icons.Kind.System,
        });
        ThemeButton.ToolTip = $"Theme: {Store.Theme} (click to switch)";
    }

    // System -> Light -> Dark -> System
    private void Theme_Click(object sender, RoutedEventArgs e) => SetTheme(Store.Theme switch
    {
        ThemeChoice.System => ThemeChoice.Light,
        ThemeChoice.Light => ThemeChoice.Dark,
        _ => ThemeChoice.System,
    });

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        if (settings != null)
        {
            settings.Activate();
            return;
        }
        settings = new SettingsWindow(this) { Owner = this };
        settings.Closed += (_, _) =>
        {
            settings = null;
            if (IsVisible)
            {
                Activate();
                Search.Focus();
            }
        };
        settings.Show();
    }
}
