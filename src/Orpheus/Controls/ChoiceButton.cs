using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orpheus.Helpers;

namespace Orpheus.Controls;

/// <summary>
/// The app's drop-down: a button showing the chosen option that opens a menu of the options. Use it instead of
/// ComboBox, which has no Orpheus style and would draw in the Windows default look.
/// </summary>
public sealed class ChoiceButton : Button
{
    readonly TextBlock _label;
    readonly List<(string Label, string Value)> _options = new();
    readonly string _empty;

    public string Value { get; private set; } = "";

    /// <summary>Raised when you pick an option (not when Value is set from code).</summary>
    public event Action<string>? Picked;

    public ChoiceButton(string emptyLabel = "Choose…")
    {
        _empty = emptyLabel;
        this.Styled("GhostButton");
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "LineStrongBrush");
        Padding = new Thickness(10, 5, 8, 5);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _label = Ui.Text("", 13);
        _label.VerticalAlignment = VerticalAlignment.Center;
        var chevron = Ui.Glyph("\uE70D", 9, "SubTextBrush");
        chevron.Margin = new Thickness(10, 1, 0, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        row.Children.Add(chevron);
        row.Children.Add(_label);
        Content = row;
        Click += (_, _) => Open();
        Refresh();
    }

    public void SetOptions(IEnumerable<(string Label, string Value)> options, string value)
    {
        _options.Clear();
        _options.AddRange(options);
        Value = value;
        Refresh();
    }

    public void Select(string value)
    {
        Value = value;
        Refresh();
    }

    public int Count => _options.Count;

    void Refresh()
    {
        var o = _options.FirstOrDefault(x => x.Value == Value);
        _label.Text = o.Label ?? (Value.Length > 0 ? Value : _empty);
        ToolTip = _label.Text;
    }

    void Open()
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.Bottom, MinWidth = ActualWidth, MaxHeight = 420 };
        if (_options.Count == 0) menu.Items.Add(new MenuItem { Header = "Nothing to choose yet", IsEnabled = false });
        foreach (var (label, value) in _options)
        {
            var v = value;
            // A TextBlock header, so underscores (huihui_ai/...) aren't taken as access keys.
            var item = new MenuItem { Header = new TextBlock { Text = label }, IsChecked = v == Value };
            item.Click += (_, _) => { Value = v; Refresh(); Picked?.Invoke(v); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
