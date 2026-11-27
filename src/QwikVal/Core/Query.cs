namespace QwikVal.Core;

/// <summary>Search query: whitespace-separated terms, all must be contained (case-insensitive, any order);
/// <c>"quoted text"</c> is one term.</summary>
public sealed class Query
{
    public IReadOnlyList<string> Terms { get; }

    private Query(List<string> terms) => Terms = terms;

    public static readonly Query Empty = new([]);

    public bool IsEmpty => Terms.Count == 0;

    public static Query Parse(string s)
    {
        var terms = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool quoted = false;
        void Flush()
        {
            if (cur.Length > 0) terms.Add(cur.ToString());
            cur.Clear();
        }
        foreach (var c in s)
        {
            if (c == '"') { quoted = !quoted; Flush(); }
            else if (char.IsWhiteSpace(c) && !quoted) Flush();
            else cur.Append(char.ToLowerInvariant(c));
        }
        Flush();
        return new Query(terms);
    }

    public bool Matches(string text) =>
        Terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sorted, merged (start, length) ranges of all term occurrences in <paramref name="text"/>.</summary>
    public List<(int Start, int Length)> Highlights(string text)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (var t in Terms)
        {
            int from = 0;
            while (from < text.Length)
            {
                int p = text.IndexOf(t, from, StringComparison.OrdinalIgnoreCase);
                if (p < 0) break;
                ranges.Add((p, p + t.Length));
                from = p + Math.Max(1, t.Length);
            }
        }
        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<(int Start, int End)>();
        foreach (var r in ranges)
        {
            if (merged.Count > 0 && r.Start <= merged[^1].End)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, r.End));
            else
                merged.Add(r);
        }
        return merged.Select(r => (r.Start, r.End - r.Start)).ToList();
    }
}
