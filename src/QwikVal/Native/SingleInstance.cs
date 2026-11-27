using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>One qwikval per user (and per QWIKVAL_HOME, so test instances do not collide with the real one).
/// A second start posts <see cref="ShowMessage"/> to the running window and exits.</summary>
internal static class SingleInstance
{
    public static readonly int ShowMessage = RegisterWindowMessageW("qwikval-show");
    private static Mutex? mutex;

    /// <summary>The window title; test instances (QWIKVAL_HOME) get a suffix so they are distinguishable.</summary>
    public static string Title { get; } = TitleFor(Environment.GetEnvironmentVariable("QWIKVAL_HOME"));

    private static string TitleFor(string? home) =>
        string.IsNullOrEmpty(home) ? "qwikval" : $"qwikval [{Path.GetFileName(home.TrimEnd('\\', '/'))}]";

    /// <summary>True when another instance runs (it was asked to show itself); false = we are the first.</summary>
    public static bool AnotherIsRunning()
    {
        var name = $@"Local\qwikval-instance-{Environment.UserName}";
        var home = Environment.GetEnvironmentVariable("QWIKVAL_HOME");
        if (!string.IsNullOrEmpty(home)) name += "-" + Fnv(home.ToLowerInvariant()).ToString("x");
        mutex = new Mutex(false, name, out bool created);
        if (created) return false; // keep `mutex` alive for the lifetime of the process
        var h = FindWindowW(null, Title);
        if (h != IntPtr.Zero)
        {
            AllowSetForegroundWindow(ASFW_ANY);
            PostMessageW(h, ShowMessage, IntPtr.Zero, IntPtr.Zero);
        }
        return true;
    }

    private static uint Fnv(string s)
    {
        uint h = 2166136261;
        foreach (char c in s)
        {
            h ^= c;
            h *= 16777619;
        }
        return h;
    }
}
