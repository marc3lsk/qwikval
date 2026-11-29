using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QwikVal.Core;

namespace QwikVal.UI;

/// <summary>The status line: a short message ("toast", optionally with Undo for a deletion) for a few seconds,
/// otherwise a hotkey problem, otherwise the number of values.</summary>
internal sealed class StatusBar
{
    private readonly TextBlock text;
    private readonly Button undoButton;
    private readonly DispatcherTimer timer = new();
    private string? toast;
    private int count;
    private string? error;

    /// <summary>The deletion that Undo would restore (only while its message is shown).</summary>
    public Removed? Undo { get; private set; }

    public StatusBar(TextBlock text, Button undoButton)
    {
        this.text = text;
        this.undoButton = undoButton;
        timer.Tick += (_, _) => Clear();
    }

    public void Toast(string message, int seconds = 4, Removed? undo = null)
    {
        toast = message;
        Undo = undo;
        undoButton.Visibility = undo != null ? Visibility.Visible : Visibility.Collapsed;
        timer.Stop();
        timer.Interval = TimeSpan.FromSeconds(seconds);
        timer.Start();
        Render();
    }

    public void Clear()
    {
        timer.Stop();
        toast = null;
        Undo = null;
        undoButton.Visibility = Visibility.Collapsed;
        Render();
    }

    /// <summary>The permanent part: number of values and the first hotkey error (null = none).</summary>
    public void Update(int values, string? hotkeyError)
    {
        count = values;
        error = hotkeyError;
        Render();
    }

    private void Render()
    {
        var (msg, brush) = toast != null ? (toast, "Accent")
            : error != null ? (error + " – fix it in Settings", "ErrorFg")
            : ($"{count} values", "WeakFg");
        text.Text = msg;
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    /// <summary>"Deleted "…"" etc.: a value or note shortened for a message.</summary>
    public static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;
}
