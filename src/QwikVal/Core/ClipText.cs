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

    /// <summary>The trimmed text when it is a single-line absolute Windows path (<c>C:\dir\file</c>, <c>C:/dir</c>,
    /// <c>\\server\share\…</c>, <c>%VAR%\…</c>, optionally in double quotes like Explorer's "Copy as path"), else null.
    /// Only the syntax is checked: the path does not have to exist (no disk / network access on the UI thread).</summary>
    public static string? FilePath(string? text)
    {
        var v = SingleLine(text);
        if (v == null) return null;
        var p = v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? v[1..^1].Trim() : v;
        int rest;
        if (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && IsSep(p[2])) rest = 3; // C:\
        else if (p.StartsWith(@"\\?\") || p.StartsWith(@"\\.\")) return FilePath(p[4..]) != null ? v : null; // verbatim
        else if (p.Length >= 5 && IsSep(p[0]) && IsSep(p[1]) && Unc(p) is int u) rest = u; // \\server\share
        else if (p.Length >= 4 && p[0] == '%' && p.IndexOf('%', 1) is int e and > 1 && (e + 1 == p.Length || IsSep(p[e + 1])))
            rest = e + 1; // %USERPROFILE%\…
        else return null;
        for (int i = rest; i < p.Length; i++)
            if (p[i] is '<' or '>' or '"' or '|' or '?' or '*' or ':' || char.IsControl(p[i])) return null;
        return v;
    }

    private static bool IsSep(char c) => c is '\\' or '/';

    /// <summary>Length of "\\server\share" (+ separator) when both parts are there, else null.</summary>
    private static int? Unc(string p)
    {
        int s = p.IndexOfAny(['\\', '/'], 2);
        if (s <= 2 || s + 1 >= p.Length) return null; // no server or share name
        int e = p.IndexOfAny(['\\', '/'], s + 1);
        if (e == s + 1) return null; // no share name
        return e < 0 ? p.Length : e + 1;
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
