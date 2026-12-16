using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.UI;

/// <summary>
/// Typing a quick note. The island never takes keyboard focus (it's a no-activate window), so notes are typed in
/// this small card just under it. Enter saves, Shift+Enter adds a line, Esc cancels; clicking away saves too.
/// </summary>
public sealed class NoteEditor : Window
{
    readonly NotesStore _store;
    readonly NoteItem? _note;
    readonly TextBox _box;
    bool _done;

    public NoteEditor(NotesStore store, NoteItem? note)
    {
        _store = store; _note = note;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize;
        Width = 408; SizeToContent = SizeToContent.Height;
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2; Top = 58;
        Title = "Bolt note";

        var orange = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));
        var grey = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        _box = new TextBox
        {
            Text = note?.Text ?? "", AcceptsReturn = false, TextWrapping = TextWrapping.Wrap,
            MinHeight = 48, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent, Foreground = Brushes.White, CaretBrush = orange, BorderThickness = new Thickness(0),
            FontSize = 15, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), SelectionBrush = orange,
        };
        // a bare template: no themed field background or focus underline, just text on the black card
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        _box.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = host };
        var title = new TextBlock { Text = note is null ? "New note" : "Edit note", Foreground = orange, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        var hint = new TextBlock { Text = "Enter to save · Shift+Enter for a new line · Esc to cancel", Foreground = grey, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        foot.Children.Add(hint);
        if (note is not null)
        {
            var del = new TextBlock { Text = "Delete", Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)), FontSize = 12.5, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            del.MouseLeftButtonUp += (_, _) => { _done = true; _store.Delete(note.Id); Log.Information("Note deleted"); Close(); };
            DockPanel.SetDock(del, Dock.Right);
            foot.Children.Add(del);
        }
        var stack = new StackPanel();
        stack.Children.Add(title); stack.Children.Add(_box); stack.Children.Add(foot);
        Content = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(24), Padding = new Thickness(20, 14, 20, 14),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Child = stack,
        };

        _box.PreviewKeyDown += OnKey;
        Loaded += (_, _) => { Activate(); _box.Focus(); _box.CaretIndex = _box.Text.Length; };
        Deactivated += (_, _) => Finish(save: true);   // clicked elsewhere: keep what was typed
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Finish(save: false); }
        else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            int at = _box.CaretIndex;
            _box.SelectedText = "\n"; _box.CaretIndex = at + 1;
        }
        else if (e.Key == Key.Enter) { e.Handled = true; Finish(save: true); }
    }

    void Finish(bool save)
    {
        if (_done) return;
        _done = true;
        if (save && _box.Text.Trim() != (_note?.Text ?? "")) _store.Save(_note?.Id, _box.Text);
        Close();
    }
}
