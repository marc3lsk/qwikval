using System.IO;
using System.Text.Json;
using QwikVal.Core;
using Xunit;

namespace QwikVal.Tests;

public class QueryTests
{
    [Fact]
    public void ParsesTermsAndQuotes()
    {
        Assert.Equal(["foo", "bar"], Query.Parse("  Foo bar ").Terms);
        Assert.Equal(["api", "dev key", "x"], Query.Parse("api \"dev key\" x").Terms);
        Assert.True(Query.Parse("   ").IsEmpty);
    }

    [Fact]
    public void AllTermsAnyOrderIgnoringCase()
    {
        var q = Query.Parse("key PROD");
        Assert.True(q.Matches("prod_api_key=123"));
        Assert.False(q.Matches("dev_api_key=123"));
    }

    [Fact]
    public void HighlightsAreMerged()
    {
        Assert.Equal([(1, 3)], Query.Parse("ab bc").Highlights("xABCx"));
        Assert.Equal([(0, 1), (2, 1)], Query.Parse("a").Highlights("aXa"));
    }
}

public class StoreTests
{
    [Fact]
    public void AddValueDedupsAndKeepsExplicit()
    {
        var s = new Store();
        s.AddAuto("x");
        var a = s.AddValue("x", "");
        var b = s.AddValue("y", "note");
        var c = s.AddValue("x", "named");
        Assert.Same(s.Items[0], a);
        Assert.Same(s.Items[1], b);
        Assert.Same(a, c);
        Assert.Equal(2, s.Items.Count);
        Assert.Equal("named", s.Items[0].Note);
        Assert.False(s.Items[0].Auto); // saved explicitly now
    }

    [Fact]
    public void HistoryTrimKeepsNotedPinnedAndExplicit()
    {
        var s = new Store { HistoryLimit = 2 };
        string[] values = ["a", "b", "c", "d", "e"];
        for (int i = 0; i < values.Length; i++)
        {
            s.AddAuto(values[i]);
            s.Items[^1].Added = 100 + i;
        }
        s.Items[0].Note = "keep";  // a
        s.Items[1].Pinned = true;  // b
        Assert.True(s.TrimHistory());
        Assert.Equal(["a", "b", "d", "e"], s.Items.Select(i => i.Value));
        s.AddAuto("d"); // re-copy: no duplicate
        Assert.Equal(4, s.Items.Count);
        Assert.False(s.TrimHistory());
    }

    [Fact]
    public void SearchOrdersPinnedThenRecent()
    {
        var s = new Store();
        s.Items.Add(new Item { Value = "old", Added = 1 });
        s.Items.Add(new Item { Value = "new", Added = 5 });
        s.Items.Add(new Item { Value = "pinned", Added = 0, Pinned = true });
        s.Items.Add(new Item { Value = "used", Added = 2, Used = 9 });
        Assert.Equal(["pinned", "used", "new", "old"], s.Search(Query.Empty).Select(i => i.Value));
        Assert.Equal(["used"], s.Search(Query.Parse("US")).Select(i => i.Value));
    }

    [Fact]
    public void ReadsTheRustVersionsDataJson()
    {
        // written by qwikval 0.1 (Rust): snake_case, extra fields (files, context) that no longer exist
        const string json = """
        {"items":[{"value":"v","note":"n","pinned":true,"added":10,"used":0,"uses":2,"auto":true},{"value":"w"}],
         "files":["C:\\x.txt"],"hotkey_show":"Ctrl+Shift+Q","hotkey_save":"Win+Alt+C","theme":"Dark",
         "hide_on_blur":false,"note_on_save":true,"context":2,"capture_clipboard":false,"history_limit":50}
        """;
        var s = JsonSerializer.Deserialize<Store>(json, Store.Json)!;
        Assert.Equal(2, s.Items.Count);
        Assert.True(s.Items[0].Pinned && s.Items[0].Auto);
        Assert.Equal(2, s.Items[0].Uses);
        Assert.Equal("", s.Items[1].Note);
        Assert.Equal("Ctrl+Shift+Q", s.HotkeyShow);
        Assert.Equal(ThemeChoice.Dark, s.Theme);
        Assert.False(s.HideOnBlur);
        Assert.False(s.CaptureClipboard);
        Assert.Equal(50, s.HistoryLimit);

        var back = JsonSerializer.Serialize(s, Store.Json);
        Assert.Contains("\"hotkey_show\"", back);
        Assert.Contains("\"theme\": \"Dark\"", back);
    }

    [Fact]
    public void MissingFieldsGetDefaults()
    {
        var s = JsonSerializer.Deserialize<Store>("""{"items":[{"value":"v"}]}""", Store.Json)!;
        Assert.Equal("Win+Alt+V", s.HotkeyShow);
        Assert.True(s.HideOnBlur);
        Assert.True(s.CaptureClipboard);
        Assert.Equal(300, s.HistoryLimit);
    }

    [Fact]
    public void TabValuesBecomeColumnsOnLoadAndRoundTrip()
    {
        var s = JsonSerializer.Deserialize<Store>(
            """{"items":[{"value":"cofidis\tC.ofidis","note":"cofidis login + pass"},{"value":"plain"},{"value":"a\t\tb "}]}""", Store.Json)!;
        s.Normalize();
        Assert.Equal(["cofidis", "C.ofidis"], s.Items[0].StoredColumns!);
        Assert.Equal("cofidis\tC.ofidis", s.Items[0].Value);
        Assert.Null(s.Items[1].StoredColumns);
        Assert.Equal(["plain"], s.Items[1].Columns);
        Assert.Equal("a\tb", s.Items[2].Value); // empty columns dropped, trimmed

        var json = JsonSerializer.Serialize(s, Store.Json);
        Assert.Contains("\"columns\"", json);
        Assert.DoesNotContain("\"columns\": null", json);
        var back = JsonSerializer.Deserialize<Store>(json, Store.Json)!;
        back.Normalize();
        Assert.Equal(["cofidis", "C.ofidis"], back.Items[0].StoredColumns!);
    }

    [Fact]
    public void NormalizeMergesValuesThatBecameEqual()
    {
        var s = new Store();
        s.Items.Add(new Item { Value = "u\tp", Note = "one", Auto = true });
        s.Items.Add(new Item { Value = "u\t p", Note = "two", Pinned = true });
        s.Normalize();
        var it = Assert.Single(s.Items);
        Assert.Equal("one | two", it.Note);
        Assert.True(it.Pinned);
        Assert.False(it.Auto);
    }

    [Fact]
    public void AddValueAndAddAutoSplitTabs()
    {
        var s = new Store();
        var it = s.AddValue("login\tpass", "n");
        Assert.Equal(["login", "pass"], it.Columns);
        Assert.Same(it, s.AddValue("login\t pass", ""));
        s.AddAuto("x\ty");
        Assert.Equal(["x", "y"], s.Items[^1].Columns);
        Assert.Equal(2, s.Items.Count);
    }

    [Fact]
    public void UpdateEditsSplitsAndDeletes()
    {
        var s = new Store();
        var it = s.AddValue("a");
        Assert.Same(it, s.Update(it, " user\tpw ", " n "));
        Assert.Equal(["user", "pw"], it.Columns);
        Assert.Equal("n", it.Note);
        Assert.Null(s.Update(it, "  ", ""));
        Assert.Empty(s.Items);
        var added = s.Update(null, "new", "note")!;
        Assert.Equal(("new", "note", false), (added.Value, added.Note, added.Auto));
    }

    [Fact]
    public void UpdateToAnExistingValueMergesInsteadOfDuplicating()
    {
        var s = new Store();
        var a = s.AddValue("a", "first");
        var b = s.AddValue("b", "second");
        b.Pinned = true;
        var result = s.Update(a, "b", "");
        Assert.Same(b, result);
        var only = Assert.Single(s.Items);
        Assert.Equal("second | first", only.Note); // empty dialog note: notes joined
        Assert.True(only.Pinned);

        var c = s.AddValue("c");
        Assert.Same(b, s.Update(c, "b", "named"));
        Assert.Equal("named", Assert.Single(s.Items).Note); // the dialog's note wins

        Assert.Same(b, s.Update(null, "b", ""));  // "new value" that exists: no duplicate, note kept
        Assert.Equal("named", Assert.Single(s.Items).Note);
    }

    [Fact]
    public void RemoveAndRestoreKeepThePosition()
    {
        var s = new Store();
        s.AddValue("a");
        var b = s.AddValue("b");
        s.AddValue("c");
        var removed = s.Remove(b)!.Value;
        Assert.Equal(["a", "c"], s.Items.Select(i => i.Value));
        s.Restore(removed);
        Assert.Equal(["a", "b", "c"], s.Items.Select(i => i.Value));
        Assert.Null(s.Remove(new Item { Value = "x" }));

        // copied again while deleted: undo merges instead of duplicating
        removed = s.Remove(b)!.Value;
        s.AddAuto("b");
        s.Restore(removed);
        Assert.Single(s.Items, i => i.Value == "b");
        Assert.False(s.Items.Single(i => i.Value == "b").Auto);
    }
}

public class ColumnCursorTests
{
    [Fact]
    public void ClampsPerRowAndKeepsTheColumnAcrossRows()
    {
        var c = new ColumnCursor();
        Assert.Equal(0, c.For(1));
        Assert.False(c.Move(1, 1));      // one-column row: key not used
        Assert.True(c.Move(1, 3));
        Assert.True(c.Move(1, 3));
        Assert.Equal(2, c.For(3));
        Assert.Equal(1, c.For(2));       // shorter row: clamped, the cursor itself stays
        Assert.Equal(2, c.For(5));
        Assert.True(c.Move(5, 3));
        Assert.Equal(2, c.For(3));       // no wrap-around
        c.Set(0);
        Assert.True(c.Move(-1, 2));
        Assert.Equal(0, c.For(2));
    }
}

public class InstallerTests
{
    [Fact]
    public void CreatesAShortcutThroughIShellLink()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qwikval-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lnk = Path.Combine(dir, "sub", "test.lnk");
            QwikVal.Native.Shortcut.Create(lnk, Environment.ProcessPath!, dir, "test");
            Assert.True(new FileInfo(lnk).Length > 0);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DeleteLaterQuotesThePathForCmd()
    {
        var args = QwikVal.Native.Installer.DeleteLaterArgs(@"C:\Users\A B\qwikval");
        Assert.StartsWith("/d /s /c \"", args);
        Assert.Contains("rmdir /s /q \"C:\\Users\\A B\\qwikval\"", args);
        Assert.DoesNotContain("\\\"", args);
    }
}

public class HotkeyTests
{
    [Fact]
    public void ParsesCommonForms()
    {
        Assert.Equal(new Hotkey(Hotkey.MOD_WIN | Hotkey.MOD_ALT, 'V'), Hotkey.Parse("Win+Alt+V"));
        Assert.Equal(new Hotkey(Hotkey.MOD_CONTROL | Hotkey.MOD_SHIFT, 0x7B), Hotkey.Parse("ctrl + shift + f12"));
        Assert.Equal(new Hotkey(Hotkey.MOD_ALT, 0x20), Hotkey.Parse("Alt+Space"));
        Assert.Equal(new Hotkey(Hotkey.MOD_CONTROL, '5'), Hotkey.Parse("Ctrl+5"));
    }

    [Theory]
    [InlineData("V")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Ctrl+F25")]
    public void RejectsBadInput(string s) => Assert.Throws<FormatException>(() => Hotkey.Parse(s));
}

public class ClipTextTests
{
    [Fact]
    public void OnlySingleLines()
    {
        Assert.Equal("abc", ClipText.SingleLine("  abc \r\n"));
        Assert.Null(ClipText.SingleLine("a\nb"));
        Assert.Null(ClipText.SingleLine("   "));
        Assert.Null(ClipText.SingleLine(null));
        Assert.Null(ClipText.SingleLine(new string('x', 1001)));
    }

    [Theory]
    [InlineData(@"C:\Users\me\file.txt")]
    [InlineData(@"c:/work/repo")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Program Files\App\a b (1).exe")]
    [InlineData(@"""C:\Program Files\App\app.exe""")] // Explorer's "Copy as path"
    [InlineData(@"\\server\share\dir\x.log")]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\C:\very\long\path")]
    [InlineData(@"%USERPROFILE%\Downloads")]
    [InlineData(@"%TEMP%")]
    public void FilePaths(string s) => Assert.Equal(s, ClipText.FilePath("  " + s + "\r\n"));

    [Theory]
    [InlineData("hello world")]
    [InlineData("abc123")]
    [InlineData("https://example.com/a/b")]
    [InlineData("/usr/local/bin")]
    [InlineData(@"dir\file.txt")]
    [InlineData("C:")]
    [InlineData("C:file")]
    [InlineData(@"C:\a" + "\n" + @"C:\b")]
    [InlineData(@"C:\a\b?.txt")]
    [InlineData(@"C:\a\*.cs")]
    [InlineData(@"C:\a:b")]
    [InlineData(@"\\server")]
    [InlineData(@"\\server\")]
    [InlineData(@"\\\share")]
    [InlineData("%%")]
    [InlineData("100% sure")]
    [InlineData(@"""not a path""")]
    [InlineData("")]
    [InlineData(null)]
    public void NotFilePaths(string? s) => Assert.Null(ClipText.FilePath(s));

    [Fact]
    public void Ago()
    {
        Assert.Equal("now", ClipText.Ago(100, 130));
        Assert.Equal("5m", ClipText.Ago(0, 300));
        Assert.Equal("3h", ClipText.Ago(0, 3 * 3600 + 5));
        Assert.Equal("2d", ClipText.Ago(0, 2 * 86400));
    }
}
