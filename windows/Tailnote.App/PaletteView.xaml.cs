using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tailnote.Core;

namespace Tailnote.App;

public enum PaletteMode { Commands, Notes, Recent, Picker, Input }

public sealed class PaletteItem
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Shortcut { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string? Color { get; init; }
    public Action? Run { get; init; }
    public double Score { get; set; }

    public Brush ChipBrush => Color != null ? (Brush)new BrushConverter().ConvertFromString(NoteFile.ColorHex(Color))! : Brushes.Transparent;
    public Visibility ChipVisibility => Color != null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>The command palette (Ctrl+K / Ctrl+P), also used for pickers and short text prompts.</summary>
public partial class PaletteView : UserControl
{
    private PaletteMode _mode;
    private Func<string, IEnumerable<PaletteItem>>? _source;
    private Action<string>? _accept;
    private IInputElement? _returnFocus;

    public PaletteView()
    {
        InitializeComponent();
    }

    public bool IsOpen => Visibility == Visibility.Visible;
    public PaletteMode Mode => _mode;

    /// <summary>Opens with a source of items for the query.</summary>
    public void Open(PaletteMode mode, string label, string placeholder, Func<string, IEnumerable<PaletteItem>> source,
        string initial = "", int selectIndex = 0)
    {
        _mode = mode;
        _source = source;
        _accept = null;
        ShowCore(label, placeholder, initial, selectIndex);
    }

    /// <summary>A text prompt; Enter takes the selected suggestion if any matches, else the typed text.</summary>
    public void OpenInput(string label, string placeholder, string initial, Action<string> accept,
        Func<string, IEnumerable<PaletteItem>>? suggestions = null)
    {
        _mode = PaletteMode.Input;
        _source = suggestions;
        _accept = accept;
        ShowCore(label, placeholder, initial, -1);
        Input.SelectAll();
    }

    private void ShowCore(string label, string placeholder, string initial, int selectIndex)
    {
        if (!IsOpen) _returnFocus = Keyboard.FocusedElement;
        ModeLabel.Text = label;
        Placeholder.Text = placeholder;
        Visibility = Visibility.Visible;
        Input.Text = initial;
        Input.CaretIndex = initial.Length;
        Refresh();
        if (selectIndex >= 0 && List.Items.Count > 0) Select(Math.Min(selectIndex, List.Items.Count - 1));
        Hint.Text = _mode switch
        {
            PaletteMode.Input => "↵ accept · esc cancel",
            PaletteMode.Recent => "ctrl+tab next · release ctrl to open",
            _ => "↑↓ select · ↵ open · / search text · # tags · esc close",
        };
        Dispatcher.BeginInvoke(() => { Input.Focus(); Keyboard.Focus(Input); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        List.ItemsSource = null;
        var back = _returnFocus;
        _returnFocus = null;
        if (back is UIElement { IsVisible: true } el) el.Focus();
    }

    public void MoveSelection(int delta)
    {
        int n = List.Items.Count;
        if (n == 0) return;
        int i = List.SelectedIndex < 0 ? (delta > 0 ? 0 : n - 1) : (List.SelectedIndex + delta + n) % n;
        Select(i);
    }

    private void Select(int i)
    {
        List.SelectedIndex = i;
        List.ScrollIntoView(List.SelectedItem);
    }

    private void Refresh()
    {
        Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_source == null) { List.ItemsSource = null; List.Visibility = Visibility.Collapsed; return; }
        var items = _source(Input.Text).Take(80).ToList();
        List.ItemsSource = items;
        List.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_mode == PaletteMode.Input)
        {
            // Only preselect a suggestion that the typed text matches exactly-ish.
            List.SelectedIndex = items.Count > 0 && Input.Text.Length > 0 &&
                                 items[0].Title.TrimStart('#').Equals(Input.Text.TrimStart('#'), StringComparison.OrdinalIgnoreCase) ? 0 : -1;
        }
        else if (items.Count > 0) List.SelectedIndex = 0;
    }

    public void Accept()
    {
        if (_mode == PaletteMode.Input)
        {
            var accept = _accept;
            string text = List.SelectedItem is PaletteItem pi ? pi.Title.TrimStart('#') : Input.Text.Trim();
            Close();
            if (text.Length > 0) accept?.Invoke(text);
            return;
        }
        if (List.SelectedItem is PaletteItem item)
        {
            Close();
            item.Run?.Invoke();
        }
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Enter: Accept(); e.Handled = true; break;
            case Key.Down: MoveSelection(1); e.Handled = true; break;
            case Key.Up: MoveSelection(-1); e.Handled = true; break;
            case Key.PageDown: MoveSelection(8); e.Handled = true; break;
            case Key.PageUp: MoveSelection(-8); e.Handled = true; break;
            case Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                MoveSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                e.Handled = true;
                break;
        }
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (_mode == PaletteMode.Recent && IsOpen && (e.Key is Key.LeftCtrl or Key.RightCtrl))
        {
            e.Handled = true;
            Accept();
        }
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListBoxItem li)
        {
            List.SelectedItem = li.DataContext;
            Accept();
        }
    }

    private void Scrim_MouseDown(object sender, MouseButtonEventArgs e) => Close();

    private void Box_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
}

/// <summary>Small fuzzy matcher: characters in order, rewarding word starts and runs.</summary>
public static class Fuzzy
{
    public static double Score(string query, string text)
    {
        if (query.Length == 0) return 1;
        int qi = 0, run = 0;
        double score = 0;
        int firstMatch = -1;
        for (int i = 0; i < text.Length && qi < query.Length; i++)
        {
            if (char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(query[qi]))
            {
                if (firstMatch < 0) firstMatch = i;
                bool wordStart = i == 0 || !char.IsLetterOrDigit(text[i - 1]) || (char.IsUpper(text[i]) && char.IsLower(text[i - 1]));
                run++;
                score += 1 + (wordStart ? 3 : 0) + (run > 1 ? 2 * run : 0);
                qi++;
            }
            else run = 0;
        }
        if (qi < query.Length) return -1;
        if (text.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score += 10;
        if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) score += 6;
        return score - firstMatch * 0.05 - text.Length * 0.01;
    }
}
