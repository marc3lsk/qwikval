using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QwikVal.Core;
using QwikVal.UI;
using Xunit;

namespace QwikVal.Tests;

/// <summary>One WPF Application on one STA thread for all UI tests (WPF allows a single Application per process).
/// Test windows never get the focus: they are shown off-screen without activation, and the fake host keeps them away
/// from the clipboard, the foreground window, the tray and data.json.</summary>
internal static class Wpf
{
    private static readonly Lazy<Dispatcher> dispatcher = new(Start);

    private static Dispatcher Start()
    {
        Dispatcher? d = null;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/qwikval;component/UI/Styles.xaml"),
            });
            Theme.Apply(ThemeChoice.Dark);
            d = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        ready.Wait();
        return d!;
    }

    /// <summary>Runs a test body on the UI thread (exceptions, failed asserts included, come back to the caller).</summary>
    public static void Run(Action body) => dispatcher.Value.Invoke(body);
}

/// <summary>Records what the window would have done to the desktop.</summary>
internal sealed class FakeHost : IAppHost
{
    public string? Clipboard;
    public int Saves, Pastes, Restores, Fronts;
    /// <summary>What the "user" does in a modal dialog (null = cancel).</summary>
    public Func<Window, bool?>? Dialog;

    public bool Integrate => false;
    public bool SetClipboard(string text)
    {
        Clipboard = text;
        return true;
    }
    public string? GetClipboard() => Clipboard;
    public void RememberPrevious(IntPtr own) { }
    public void RestorePrevious() => Restores++;
    public void MoveToCursorMonitor(IntPtr own) { }
    public void BringToFront(Window window, IInputElement focus) => Fronts++;
    public void SendPaste() => Pastes++;
    public void Save(Store store) => Saves++;
    public bool? ShowDialog(Window dialog) => Dialog?.Invoke(dialog);
}

public class UiTests
{
    /// <summary>A main window over the given values, shown off-screen without activation (like after the show hotkey).</summary>
    private static (MainWindow Win, FakeHost Host) Open(params (string Value, string Note)[] values)
    {
        var store = new Store();
        long t = 1000;
        foreach (var (v, n) in values)
        {
            var it = store.AddValue(v, n);
            it.Added = t--; // first value = most recent = top row
        }
        var host = new FakeHost();
        var w = new MainWindow(store, host)
        {
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
        };
        new WindowInteropHelper(w).EnsureHandle(); // like Program
        w.ShowMain();
        w.UpdateLayout();
        return (w, host);
    }

    private static readonly (string, string)[] Accounts =
        [("u1\tp1", "acc one"), ("u2\tp2", "acc two"), ("u3\tp3", "acc three"), ("plain", "single")];

    private static RowVm Selected(MainWindow w) => (RowVm)w.List.SelectedItem;

    private static int ActiveColumn(MainWindow w) => Selected(w).Columns.Single(c => c.IsActive).Index;

    private static void Type(MainWindow w, string search)
    {
        w.Search.Text = search;
        w.Search.CaretIndex = search.Length;
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t && match(t)) return t;
            if (Find(c, match) is { } found) return found;
        }
        return null;
    }

    private static void Click(UIElement e) =>
        e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

    [Fact]
    public void WindowStaysInTheBackground() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            Assert.True(w.IsVisible);
            Assert.False(w.IsActive);
            Assert.Equal(1, host.Fronts); // ShowMain asked the host, which did nothing
            Assert.Equal(4, w.List.Items.Count);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void ArrowsMoveBetweenColumnsAndBack() => Wpf.Run(() =>
    {
        var (w, _) = Open(Accounts);
        try
        {
            Type(w, "acc");
            Assert.Equal(3, w.List.Items.Count);
            Assert.Equal(0, ActiveColumn(w));
            Assert.True(w.HandleKey(Key.Right, ModifierKeys.None));
            Assert.Equal(1, ActiveColumn(w));
            Assert.True(w.HandleKey(Key.Right, ModifierKeys.None)); // last column: stays
            Assert.Equal(1, ActiveColumn(w));
            Assert.True(w.HandleKey(Key.Down, ModifierKeys.None));  // the column is kept on the next row
            Assert.Equal("acc two", Selected(w).Note);
            Assert.Equal(1, ActiveColumn(w));
            Assert.True(w.HandleKey(Key.Left, ModifierKeys.None));  // back, with the caret at the end
            Assert.Equal(0, ActiveColumn(w));
            Assert.False(w.HandleKey(Key.Left, ModifierKeys.None)); // first column: the caret moves instead
            w.Search.CaretIndex = 1;
            Assert.False(w.HandleKey(Key.Right, ModifierKeys.None)); // caret inside the text: not a column key
            Assert.True(w.HandleKey(Key.Tab, ModifierKeys.None));
            Assert.Equal(1, ActiveColumn(w));
            Assert.True(w.HandleKey(Key.Tab, ModifierKeys.Shift));
            Assert.Equal(0, ActiveColumn(w));
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void OneColumnRowsLeaveArrowsToTheSearchBox() => Wpf.Run(() =>
    {
        var (w, _) = Open(Accounts);
        try
        {
            Type(w, "plain");
            Assert.False(w.HandleKey(Key.Right, ModifierKeys.None));
            Assert.False(w.HandleKey(Key.Left, ModifierKeys.None));
            Assert.True(w.HandleKey(Key.Tab, ModifierKeys.None)); // Tab never leaves the search box
            Assert.Equal(0, ActiveColumn(w));
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void EnterCopiesTheActiveColumnAndHides() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            w.HandleKey(Key.Right, ModifierKeys.None);
            var item = Selected(w).Item;
            Assert.True(w.HandleKey(Key.Enter, ModifierKeys.None));
            Assert.Equal("p1", host.Clipboard);
            Assert.False(w.IsVisible);
            Assert.Equal(1, host.Restores); // focus back to the previous window
            Assert.Equal(0, host.Pastes);
            Assert.Equal(1, item.Uses);
            w.FlushSave();
            Assert.Equal(1, host.Saves);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void CtrlEnterPastesTheActiveColumn() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            Assert.True(w.HandleKey(Key.Enter, ModifierKeys.Control));
            Assert.Equal("u1", host.Clipboard);
            Assert.Equal(1, host.Pastes);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void ClickOnACellCopiesThatColumnAndClickOnTheRowTheActiveOne() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            var cell = Find<Border>(w.List, b => b.Name == "Cell" && b.DataContext is ColumnVm { Index: 1, Row.Item.Note: "acc two" });
            Assert.NotNull(cell);
            Click(cell);
            Assert.Equal("p2", host.Clipboard);
            Assert.False(w.IsVisible);

            w.ShowMain(); // the clicked column stays active
            w.UpdateLayout();
            var card = Find<Border>(w.List, b => b.Name == "Card" && b.DataContext is RowVm { Item.Note: "acc three" });
            Assert.NotNull(card);
            Click(card);
            Assert.Equal("p3", host.Clipboard);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void CopyAllJoinsTheColumnsWithTabs() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            w.Do(MainWindow.Act.CopyAll, Selected(w));
            Assert.Equal("u1\tp1", host.Clipboard);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void ShiftDeleteDeletesAndUndoRestores() => Wpf.Run(() =>
    {
        var (w, _) = Open(Accounts);
        try
        {
            Assert.True(w.HandleKey(Key.Delete, ModifierKeys.Shift));
            Assert.Equal(3, w.Store.Items.Count);
            Assert.Equal("acc two", Selected(w).Note); // the next row is selected
            Assert.StartsWith("Deleted \"acc one\"", w.Status.Text);
            Assert.Equal(Visibility.Visible, w.UndoButton.Visibility);
            w.UndoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(4, w.Store.Items.Count);
            Assert.Equal("u1\tp1", w.Store.Items[0].Value); // back at its old position
            Assert.Equal(Visibility.Collapsed, w.UndoButton.Visibility);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void F2EditsColumnsAndMergesIntoAnExistingValue() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            host.Dialog = d =>
            {
                var dlg = (EditWindow)d;
                Assert.Equal(["u1", "p1"], dlg.Columns.Select(c => c.Text));
                dlg.Columns[1].Text = "new-pass";
                dlg.Columns.Add(new EditColumn("3rd"));
                return true;
            };
            Assert.True(w.HandleKey(Key.F2, ModifierKeys.None));
            Assert.Equal(["u1", "new-pass", "3rd"], w.Store.Items[0].Columns);
            Assert.Equal(3, Selected(w).Columns.Count);

            // editing a value into one that exists: one item, not two
            Type(w, "plain");
            host.Dialog = d =>
            {
                var dlg = (EditWindow)d;
                dlg.Columns[0].Text = "u2";
                dlg.Columns.Add(new EditColumn("p2"));
                dlg.NoteBox.Text = "";
                return true;
            };
            w.HandleKey(Key.F2, ModifierKeys.None);
            Assert.Equal(3, w.Store.Items.Count);
            Assert.Equal("acc two | single", w.Store.Items.Single(i => i.Value == "u2\tp2").Note);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void CancelledEditChangesNothing() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            host.Dialog = d =>
            {
                ((EditWindow)d).Columns[0].Text = "changed";
                return false;
            };
            w.HandleKey(Key.F2, ModifierKeys.None);
            Assert.Equal("u1\tp1", w.Store.Items[0].Value);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void EscapeClearsTheSearchThenHides() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            Type(w, "acc");
            Assert.True(w.HandleKey(Key.Escape, ModifierKeys.None));
            Assert.Equal("", w.Search.Text);
            Assert.True(w.IsVisible);
            Assert.True(w.HandleKey(Key.Escape, ModifierKeys.None));
            Assert.False(w.IsVisible);
            Assert.Equal(1, host.Restores);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void SaveHotkeyStoresTheClipboardText() => Wpf.Run(() =>
    {
        var (w, host) = Open(Accounts);
        try
        {
            w.Store.NoteOnSave = false;
            host.Clipboard = "from\tclipboard";
            w.SaveClipboardHotkey();
            var it = w.Store.Items.Single(i => i.Value == "from\tclipboard");
            Assert.Equal(["from", "clipboard"], it.Columns);
            Assert.False(it.Auto);
            Assert.Equal("Value saved", w.Status.Text);
        }
        finally { w.Close(flush: false); }
    });

    [Fact]
    public void RealKeyEventsReachTheWindow() => Wpf.Run(() =>
    {
        var (w, _) = Open(Accounts);
        try
        {
            // a routed PreviewKeyDown on the search box, as the keyboard would raise it (no modifiers held)
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Down)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            w.Search.RaiseEvent(e);
            Assert.True(e.Handled);
            Assert.Equal(1, w.List.SelectedIndex);
        }
        finally { w.Close(flush: false); }
    });
}
