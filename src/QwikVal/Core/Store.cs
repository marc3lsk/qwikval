using System.Text.Json;
using System.Text.Json.Serialization;

namespace QwikVal.Core;

/// <summary>One saved value. JSON field names match the old Rust version (snake_case), so data.json stays compatible.</summary>
public sealed class Item
{
    private string value = "";

    /// <summary>The whole value. With several columns it is the columns joined with a tab (search, duplicates,
    /// "copy all columns", older versions). Set once (JSON / initializer); later changes go through <see cref="SetValue"/>.</summary>
    public string Value
    {
        get => value;
        init => this.value = value;
    }

    /// <summary>The stored columns (JSON <c>columns</c>): two or more, or null for a plain one-column value.</summary>
    [JsonInclude, JsonPropertyName("columns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? StoredColumns { get; private set; }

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

    /// <summary>The columns to show and copy: the stored ones, or just <see cref="Value"/>.</summary>
    [JsonIgnore] public IReadOnlyList<string> Columns => StoredColumns is { Count: > 1 } c ? c : [Value];

    /// <summary>A new item with a normalized value (see <see cref="SetValue"/>).</summary>
    public static Item Create(string value, string note = "", bool auto = false)
    {
        var it = new Item { Note = note, Auto = auto, Added = Store.Now() };
        it.SetValue(value);
        return it;
    }

    /// <summary>The normalized form of a text: what <see cref="Value"/> becomes after <see cref="SetValue"/>.</summary>
    public static string NormalizeValue(string text) => Create(text).Value;

    /// <summary>Sets the value; a tab separates columns (a pasted spreadsheet row, "login⇥password"). Columns are
    /// trimmed and empty ones dropped; a single column is a plain value.</summary>
    public void SetValue(string text)
    {
        if (!text.Contains('\t'))
        {
            StoredColumns = null;
            value = text;
            return;
        }
        var c = text.Split('\t').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        StoredColumns = c.Count > 1 ? c : null;
        value = string.Join('\t', c);
    }

    /// <summary>After loading: columns and value in sync (stored columns win, old tab values become columns).</summary>
    internal void Normalize() => SetValue(StoredColumns is { Count: > 1 } c ? string.Join('\t', c) : value);

    /// <summary>Takes over another item for the same value: notes joined, pinned / explicit / counters kept.</summary>
    internal void Absorb(Item other, string? note = null)
    {
        if (note != null) Note = note;
        else if (other.Note.Length > 0 && !Note.Contains(other.Note))
            Note = Note.Length > 0 ? Note + " | " + other.Note : other.Note;
        Pinned |= other.Pinned;
        Auto &= other.Auto;
        Added = Math.Max(Added, other.Added);
        Used = Math.Max(Used, other.Used);
        Uses += other.Uses;
    }
}

public enum ThemeChoice { System, Light, Dark }

/// <summary>A deleted item and where it was, for undo (<see cref="Store.Restore"/>).</summary>
public readonly record struct Removed(int Index, Item Item);

/// <summary>Persisted state: <c>%APPDATA%\qwikval\data.json</c> (folder overridable with QWIKVAL_HOME). All changes to
/// the items go through the methods here, so values stay unique and normalized.</summary>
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

    /// <summary>Writes data.json atomically (temp file + move).</summary>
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
        foreach (var it in Items) it.Normalize();
        var seen = new Dictionary<string, Item>();
        Items.RemoveAll(it =>
        {
            if (seen.TryGetValue(it.Value, out var first))
            {
                first.Absorb(it);
                return true;
            }
            seen[it.Value] = it;
            return false;
        });
    }

    private Item? Find(string value, Item? except = null) => Items.Find(it => it != except && it.Value == value);

    /// <summary>Saves a value explicitly (save hotkey), or moves an identical one to the top (no duplicates). A
    /// non-empty note replaces the old one.</summary>
    public Item AddValue(string value, string note = "")
    {
        var fresh = Item.Create(value, note);
        if (Find(fresh.Value) is not { } it)
        {
            Items.Add(fresh);
            return fresh;
        }
        it.Added = Now();
        it.Auto = false; // saved explicitly: keep it
        if (note.Length > 0) it.Note = note;
        return it;
    }

    /// <summary>Clipboard history: a new auto item, or an existing one moved to the top.</summary>
    public void AddAuto(string value)
    {
        var fresh = Item.Create(value, auto: true);
        if (Find(fresh.Value) is { } it) it.Added = Now();
        else Items.Add(fresh);
    }

    /// <summary>Result of the edit dialog. item null = new value. An empty value deletes the item (returns null). A
    /// value that another item already has is merged into that one (a non-empty note from the dialog wins, otherwise
    /// the notes are joined). Returns the item that now holds the value.</summary>
    public Item? Update(Item? item, string value, string note)
    {
        value = Item.NormalizeValue(value.Trim());
        note = note.Trim();
        if (value.Length == 0)
        {
            if (item != null) Items.Remove(item);
            return null;
        }
        if (Find(value, item) is { } other)
        {
            if (item != null)
            {
                other.Absorb(item, note.Length > 0 ? note : null);
                Items.Remove(item);
            }
            else if (note.Length > 0) other.Note = note;
            other.Auto = false;
            other.Added = Now();
            return other;
        }
        if (item == null)
        {
            item = Item.Create(value, note);
            Items.Add(item);
            return item;
        }
        item.SetValue(value);
        item.Note = note;
        item.Auto = false; // edited by hand: keep it
        return item;
    }

    /// <summary>Deletes an item; the result restores it (<see cref="Restore"/>).</summary>
    public Removed? Remove(Item item)
    {
        int i = Items.IndexOf(item);
        if (i < 0) return null;
        Items.RemoveAt(i);
        return new Removed(i, item);
    }

    /// <summary>Undo of <see cref="Remove"/>: back to its old position, unless the value was added again meanwhile.</summary>
    public void Restore(Removed r)
    {
        if (Find(r.Item.Value) is { } again)
        {
            again.Absorb(r.Item);
            return;
        }
        Items.Insert(Math.Min(r.Index, Items.Count), r.Item);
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
