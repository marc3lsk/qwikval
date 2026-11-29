using System.Text.Json;
using System.Text.Json.Serialization;

namespace QwikVal.Core;

/// <summary>One saved value. JSON field names match the old Rust version (snake_case), so data.json stays compatible.</summary>
public sealed class Item
{
    /// <summary>The whole value. With <see cref="Columns"/> it is the columns joined with a tab (search, duplicates,
    /// "copy all columns", older versions).</summary>
    public string Value { get; set; } = "";
    /// <summary>Two or more columns (e.g. login, password), each copied on its own; null = a plain one-column value.
    /// Change only via <see cref="SetColumns"/>, which keeps <see cref="Value"/> in sync.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Columns { get; set; }
    public string Note { get; set; } = "";
    public bool Pinned { get; set; }
    /// <summary>Unix seconds.</summary>
    public long Added { get; set; }
    /// <summary>Unix seconds of the last copy (0 = never).</summary>
    public long Used { get; set; }
    public int Uses { get; set; }
    /// <summary>Recorded automatically from the clipboard. Dropped (oldest first) beyond <see cref="Store.HistoryLimit"/>
    /// unless it got a note or a pin, or was saved explicitly.</summary>
    public bool Auto { get; set; }

    [JsonIgnore] public long Recency => Math.Max(Used, Added);
    [JsonIgnore] public bool Disposable => Auto && !Pinned && Note.Length == 0;

    /// <summary>The columns to show / copy: <see cref="Columns"/>, or just <see cref="Value"/>.</summary>
    [JsonIgnore] public IReadOnlyList<string> Cols => Columns is { Count: > 1 } c ? c : [Value];

    /// <summary>Sets the columns (trimmed, empty ones dropped); one column = plain value.</summary>
    public void SetColumns(IEnumerable<string> cols)
    {
        var c = cols.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        Columns = c.Count > 1 ? c : null;
        Value = string.Join('\t', c);
    }

    /// <summary>A tab separates columns (a pasted spreadsheet row, old "login⇥password" values).</summary>
    public void SplitTabs()
    {
        if (Columns is { Count: > 1 }) SetColumns(Columns);
        else if (Value.Contains('\t')) SetColumns(Value.Split('\t'));
        else Columns = null;
    }

    public Item Clone() => (Item)MemberwiseClone();
}

public enum ThemeChoice { System, Light, Dark }

/// <summary>Persisted state: <c>%APPDATA%\qwikval\data.json</c> (folder overridable with QWIKVAL_HOME). Saved atomically after every change.</summary>
public sealed class Store
{
    public List<Item> Items { get; set; } = [];
    /// <summary>Global hotkey that shows / hides the window.</summary>
    public string HotkeyShow { get; set; } = "Win+Alt+V";
    /// <summary>Global hotkey that saves the clipboard text as a value.</summary>
    public string HotkeySave { get; set; } = "Win+Alt+C";
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public bool HideOnBlur { get; set; } = true;
    public bool NoteOnSave { get; set; } = true;
    public bool CaptureClipboard { get; set; } = true;
    public int HistoryLimit { get; set; } = 300;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static string DataDir()
    {
        var home = Environment.GetEnvironmentVariable("QWIKVAL_HOME");
        if (!string.IsNullOrEmpty(home)) return home;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "qwikval");
    }

    public static string DataFile() => Path.Combine(DataDir(), "data.json");

    public static Store Load()
    {
        var file = DataFile();
        if (!File.Exists(file)) return new Store();
        try
        {
            var s = JsonSerializer.Deserialize<Store>(File.ReadAllText(file), Json) ?? new Store();
            s.Normalize();
            return s;
        }
        catch (Exception)
        {
            // Never lose the user's values: keep the unreadable file next to the new one.
            try { File.Copy(file, Path.Combine(DataDir(), $"data.broken-{Now()}.json"), true); } catch { }
            return new Store();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir());
        var tmp = DataFile() + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, DataFile(), overwrite: true);
    }

    /// <summary>After loading: values with a tab become columns, columns and value are in sync, and values that
    /// became equal that way are merged (the first one stays, notes are joined).</summary>
    public void Normalize()
    {
        foreach (var it in Items) it.SplitTabs();
        var seen = new Dictionary<string, Item>();
        Items.RemoveAll(it =>
        {
            if (!seen.TryGetValue(it.Value, out var first))
            {
                seen[it.Value] = it;
                return false;
            }
            if (it.Note.Length > 0 && !first.Note.Contains(it.Note))
                first.Note = first.Note.Length > 0 ? first.Note + " | " + it.Note : it.Note;
            first.Pinned |= it.Pinned;
            first.Auto &= it.Auto;
            first.Added = Math.Max(first.Added, it.Added);
            first.Used = Math.Max(first.Used, it.Used);
            first.Uses += it.Uses;
            return true;
        });
    }

    /// <summary>Adds a value explicitly (a tab separates columns), or moves an identical one to the top (no
    /// duplicates). Returns its index.</summary>
    public int AddValue(string value, string note)
    {
        var probe = new Item { Value = value };
        probe.SplitTabs();
        value = probe.Value;
        int i = Items.FindIndex(it => it.Value == value);
        if (i >= 0)
        {
            var it = Items[i];
            it.Added = Now();
            it.Auto = false; // saved explicitly: keep it
            if (note.Length > 0) it.Note = note;
            return i;
        }
        probe.Note = note;
        probe.Added = Now();
        Items.Add(probe);
        return Items.Count - 1;
    }

    /// <summary>Clipboard history: a new auto item, or an existing one moved to the top.</summary>
    public void AddAuto(string value)
    {
        var probe = new Item { Value = value, Added = Now(), Auto = true };
        probe.SplitTabs();
        var it = Items.Find(x => x.Value == probe.Value);
        if (it != null) { it.Added = Now(); return; }
        Items.Add(probe);
    }

    /// <summary>Drops the oldest auto items without note / pin beyond <see cref="HistoryLimit"/>. True when something was removed.</summary>
    public bool TrimHistory()
    {
        var disposable = Items.Where(it => it.Disposable).OrderBy(it => it.Recency).ToList();
        int drop = disposable.Count - HistoryLimit;
        if (drop <= 0) return false;
        var remove = disposable.Take(drop).ToHashSet();
        Items.RemoveAll(remove.Contains);
        return true;
    }

    public void MarkUsed(Item it)
    {
        it.Used = Now();
        it.Uses++;
    }

    /// <summary>Items matching the query: pinned first, then most recently copied / added.</summary>
    public List<Item> Search(Query q) =>
        Items.Where(it => q.IsEmpty || q.Matches(it.Value + "\n" + it.Note))
             .OrderByDescending(it => it.Pinned)
             .ThenByDescending(it => it.Recency)
             .ToList();
}
