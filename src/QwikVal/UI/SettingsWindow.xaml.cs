using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QwikVal.Core;
using QwikVal.Native;

namespace QwikVal.UI;

/// <summary>Settings in their own window (owned by the main window, closed when it hides). Changes apply immediately.</summary>
public partial class SettingsWindow : Window
{
    private readonly MainWindow main;
    private Store Store => main.Store;

    public SettingsWindow(MainWindow main)
    {
        this.main = main;
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        ShowBox.Text = Store.HotkeyShow;
        SaveBox.Text = Store.HotkeySave;
        CaptureBox.IsChecked = Store.CaptureClipboard;
        LimitBox.Text = Store.HistoryLimit.ToString();
        BlurBox.IsChecked = Store.HideOnBlur;
        NoteBox.IsChecked = Store.NoteOnSave;
        AutostartBox.IsChecked = Autostart.Enabled();
        DataPath.Text = "Data: " + Store.DataFile();
        DataPath.ToolTip = Store.DataFile();
        UpdateHotkeyState();
        UpdateTheme();
    }

    private void UpdateHotkeyState()
    {
        void One(TextBlock t, int i)
        {
            if (main.Hotkeys.Errors[i] is { } e)
            {
                t.Text = e;
                t.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFg");
            }
            else
            {
                t.Text = main.Hotkeys.Active[i] ? "✔ active" : "off";
                t.SetResourceReference(TextBlock.ForegroundProperty, "WeakFg");
            }
        }
        One(ShowState, 0);
        One(SaveState, 1);
    }

    private void UpdateTheme()
    {
        ThemeSystem.IsChecked = Store.Theme == ThemeChoice.System;
        ThemeLight.IsChecked = Store.Theme == ThemeChoice.Light;
        ThemeDark.IsChecked = Store.Theme == ThemeChoice.Dark;
    }

    private void ApplyHotkeys_Click(object sender, RoutedEventArgs e)
    {
        main.ApplyHotkeys(ShowBox.Text, SaveBox.Text);
        UpdateHotkeyState();
    }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        Store.CaptureClipboard = CaptureBox.IsChecked == true;
        Store.HideOnBlur = BlurBox.IsChecked == true;
        Store.NoteOnSave = NoteBox.IsChecked == true;
        main.SaveStore();
    }

    private void Limit_LostFocus(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(LimitBox.Text.Trim(), out int n))
        {
            Store.HistoryLimit = Math.Clamp(n, 10, 5000);
            Store.TrimHistory();
            main.SaveStore();
        }
        LimitBox.Text = Store.HistoryLimit.ToString();
    }

    private void Autostart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Autostart.Set(AutostartBox.IsChecked == true);
            Error.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Error.Text = "Autostart: " + ex.Message;
            Error.Visibility = Visibility.Visible;
        }
        AutostartBox.IsChecked = Autostart.Enabled();
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var t = sender == ThemeLight ? ThemeChoice.Light : sender == ThemeDark ? ThemeChoice.Dark : ThemeChoice.System;
        main.SetTheme(t);
        UpdateTheme();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Limit_LostFocus(sender, e);
        Close();
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => main.Quit();
}
