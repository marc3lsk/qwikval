namespace QwikVal.Core;

public static class ClipText
{
    /// <summary>Longer texts are not stored.</summary>
    public const int MaxChars = 1000;

    /// <summary>The trimmed text when it is one non-empty line of at most <see cref="MaxChars"/> characters, else null.</summary>
    public static string? SingleLine(string? text)
    {
        var v = text?.Trim();
        if (string.IsNullOrEmpty(v) || v.Contains('\n') || v.Contains('\r') || v.Length > MaxChars) return null;
        return v;
    }

    /// <summary>"now", "5m", "3h", "12d" since a unix timestamp.</summary>
    public static string Ago(long ts, long now)
    {
        long s = Math.Max(0, now - ts);
        return s switch
        {
            < 60 => "now",
            < 3600 => $"{s / 60}m",
            < 86400 => $"{s / 3600}h",
            _ => $"{s / 86400}d",
        };
    }
}
