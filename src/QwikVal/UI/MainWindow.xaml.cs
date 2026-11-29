using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QwikVal.Core;
using QwikVal.Native;

namespace QwikVal.UI;

/// <summary>The launcher window. This part: the window as the app's shell – native handle and message hook (global
/// hotkeys, clipboard history, tray, "show" from a 2nd start), show / hide, saving, theme, settings. The list, keys
/// and actions are in MainWindow.List.cs. Closing only hides the window.</summary>
public partial class MainWindow : Window
{
    public Store Store { get; }
    internal Hotkeys Hotkeys { get; private set; } = null!;

    private readonly IAppHost host;
    private IntPtr hwnd;
    private Tray? tray;
    private ClipboardHistory? history;
    private readonly StatusBar status;
    private DateTime blurGrace = DateTime.MinValue;
    private int dialogs; // open modal dialogs (edit)
    private SettingsWindow? settings;
    private bool quitting;
    /// <summary>Saving is deferred a little, so a burst of changes (copies, typing in Settings) writes data.json once.</summary>
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public MainWindow(Store store) : this(store, new DesktopHost()) { }

    internal MainWindow(Store store, IAppHost host)
    {
        Store = store;
        this.host = host;
        InitializeComponent();
        status = new StatusBar(Status, UndoButton);
        HighlightText.SetSelection(this, selection);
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
        saveTimer.Tick += (_, _) => FlushSave();
        SourceInitialized += (_, _) => Init();
    }

    /// <summary>Runs once the native handle exists (Program calls EnsureHandle before the window is ever shown).</summary>
    private void Init()
    {
        hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        Theme.TitleBar(this);
        Hotkeys = new Hotkeys(hwnd);
        if (host.Integrate) Integrate();
        if (Store.TrimHistory()) SaveStore();
        Refresh(false);
    }

    /// <summary>Global hotkeys, tray icon, clipboard history, flush on sign-out (not in UI tests).</summary>
    private void Integrate()
    {
        Hotkeys.Register(Store.HotkeyShow, Store.HotkeySave);
        tray = new Tray(hwnd);
        tray.Menu.Add(("Show qwikval", ShowMain));
        tray.Menu.Add(("Settings…", () => { ShowMain(); OpenSettings(); }));
        tray.Menu.Add((null, null));
        tray.Menu.Add(("Quit", Quit));
        tray.LeftClick += () => { if (IsVisible) HideMain(false); else ShowMain(); };
        history = new ClipboardHistory(Store, hwnd);
        history.Recorded += () =>
        {
            SaveStore();
            if (IsVisible) Refresh(true);
        };
        // Windows sign-out / shutdown: write a pending save now
        Application.Current.SessionEnding += (_, _) => FlushSave();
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
            history?.OnClipboardUpdate();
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
        host.RememberPrevious(hwnd);
        if (!IsVisible) host.MoveToCursorMonitor(hwnd);
        Search.Text = "";
        Refresh(false);
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        host.BringToFront(this, Search);
        blurGrace = DateTime.Now.AddMilliseconds(400);
    }

    /// <summary>restorePrev: give the focus back to the window that was active before (needed for Ctrl+Enter paste).</summary>
    public void HideMain(bool restorePrev)
    {
        settings?.Close();
        Search.Text = "";
        Hide();
        if (restorePrev) host.RestorePrevious();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (Store.HideOnBlur && dialogs == 0 && settings == null && DateTime.Now > blurGrace && IsVisible) HideMain(false);
    }

    public void Quit()
    {
        Close(flush: true);
        Application.Current.Shutdown();
    }

    /// <summary>Really closes the window (Quit; UI tests): pending save, hotkeys, tray, clipboard listener.</summary>
    internal void Close(bool flush)
    {
        quitting = true;
        if (flush) FlushSave();
        else saveTimer.Stop();
        tray?.Dispose();
        Hotkeys?.UnregisterAll();
        history?.Stop();
        Close();
    }

    // ------------------------------------------------------------------ saving

    /// <summary>Schedules writing data.json (after every store change).</summary>
    public void SaveStore()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    /// <summary>Writes a pending save now.</summary>
    internal void FlushSave()
    {
        if (!saveTimer.IsEnabled) return;
        saveTimer.Stop();
        try
        {
            host.Save(Store);
        }
        catch (Exception e)
        {
            status.Toast($"Saving failed: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ status, theme, settings

    public void UpdateStatus() => status.Update(rows.Count, Hotkeys?.FirstError);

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
            if (IsVisible) host.BringToFront(this, Search);
        };
        settings.Show();
    }
}
