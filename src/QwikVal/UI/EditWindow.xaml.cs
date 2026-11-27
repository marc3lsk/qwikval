using System.Windows;

namespace QwikVal.UI;

/// <summary>New / edit value dialog (single-line value + optional note).</summary>
public partial class EditWindow : Window
{
    public string Value => ValueBox.Text;
    public string Note => NoteBox.Text;

    public EditWindow(string value, string note, bool isNew, bool fromHotkey)
    {
        InitializeComponent();
        Title = isNew ? "New value" : "Edit value";
        ValueBox.Text = value;
        NoteBox.Text = note;
        if (fromHotkey) FromHotkeyHint.Visibility = Visibility.Visible;
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        Loaded += (_, _) =>
        {
            // new value without text: start in the value box; otherwise name it
            var box = isNew && value.Length == 0 ? ValueBox : NoteBox;
            box.Focus();
            box.SelectAll();
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
