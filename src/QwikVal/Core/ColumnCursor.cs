namespace QwikVal.Core;

/// <summary>The active column of the list (Tab / Shift+Tab, click on a cell). It is kept while moving between rows,
/// so going down a list of login⇥password values stays on the passwords; each row clamps it to its own columns.</summary>
public sealed class ColumnCursor
{
    private int col;

    /// <summary>The active column for a row with <paramref name="count"/> columns.</summary>
    public int For(int count) => Math.Clamp(col, 0, Math.Max(0, count - 1));

    public void Set(int index) => col = Math.Max(0, index);

    /// <summary>Moves within a row of <paramref name="count"/> columns. False for a one-column row (key not used).</summary>
    public bool Move(int delta, int count)
    {
        if (count < 2) return false;
        col = Math.Clamp(For(count) + delta, 0, count - 1);
        return true;
    }
}
