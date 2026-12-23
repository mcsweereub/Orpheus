using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Controls;

/// <summary>The card frame around a widget: header, options menu, resizing and drag-to-reorder.</summary>
public class WidgetHost : Border, IScalable
{
    readonly ScaleTransform _scale = new(1, 1);

    /// <summary>Scales header and widget together so the widget lays out at its design size.</summary>
    public void SetScale(double scale)
    {
        if (Math.Abs(_scale.ScaleX - scale) < 0.001) return;
        _scale.ScaleX = _scale.ScaleY = scale;
    }

    public WidgetConfig Config { get; }
    public WidgetInfo Info { get; }
    public WidgetBase Widget { get; }

    public event Action<WidgetHost, WidgetHost>? ReorderRequested;
    public event Action<WidgetHost>? RemoveRequested;

    readonly Button _menuBtn;
    readonly TextBlock? _title;
    Point? _dragStart;
    bool _menuOpen;

    public WidgetHost(WidgetConfig config, WidgetInfo info, WidgetBase widget)
    {
        Config = config;
        Info = info;
        Widget = widget;

        SetResourceReference(CornerRadiusProperty, "Radius");
        BorderThickness = new Thickness(1);
        ResetBorder();
        AllowDrop = true;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());

        var header = new DockPanel
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(16, 8, 8, 0),
            Height = 32,
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to move",
        };
        ToolTipService.SetInitialShowDelay(header, 1200);

        _menuBtn = Ui.IconButton("", "Widget options", ShowMenu);
        _menuBtn.Width = _menuBtn.Height = 28;
        _menuBtn.FontSize = 12;
        _menuBtn.Opacity = 0;
        _menuBtn.Cursor = Cursors.Hand;
        DockPanel.SetDock(_menuBtn, Dock.Right);
        header.Children.Add(_menuBtn);

        if (widget.ShowTitle)
        {
            // A quiet title (the accent is kept for what matters). Sentence case rather than tracked capitals,
            // which don't fit names like "System Monitor" on a small card.
            var icon = Ui.Glyph(info.Glyph, 12, "FaintBrush");
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 8, 0);
            header.Children.Add(icon);
            _title = Ui.Text(TitleText, 13, "SubTextBrush");
            _title.VerticalAlignment = VerticalAlignment.Center;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(_title);
        }
        else header.Children.Add(new Border());

        grid.Children.Add(header);
        var content = new Border { Padding = new Thickness(16, 2, 16, 16), Child = widget };
        Grid.SetRow(content, 1);
        if (!widget.ShowTitle)
        {
            // No title: the widget gets the whole card (the header strip only overlays it for drag and ⋯).
            Grid.SetRow(content, 0);
            Grid.SetRowSpan(content, 2);
            content.Padding = new Thickness(16, 16, 16, 16);
            Panel.SetZIndex(header, 1);
        }
        // Bands and frameless widgets lay themselves out (their own padding, no scaling).
        if (widget.FullWidth || widget.Frameless) content.Padding = new Thickness(0);
        if (widget.FullWidth)
        {
            // Only a small handle in the top-right corner, so the band's own buttons stay clickable.
            header.Margin = new Thickness(0, 4, 4, 0);
            header.HorizontalAlignment = HorizontalAlignment.Right;
            header.VerticalAlignment = VerticalAlignment.Top;
            header.Width = 32;
        }
        grid.Children.Add(content);
        if (!widget.FullWidth) grid.LayoutTransform = _scale;
        Child = grid;

        // Under the pointer a card lifts by two pixels and shows its ⋯.
        var lift = new TranslateTransform();
        RenderTransform = lift;
        MouseEnter += (_, _) => { _menuBtn.Opacity = 1; Motion.Ease(lift, TranslateTransform.YProperty, -2); };
        MouseLeave += (_, _) => { if (!_menuOpen) _menuBtn.Opacity = 0; Motion.Ease(lift, TranslateTransform.YProperty, 0); };

        header.MouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        header.MouseLeftButtonUp += (_, _) => _dragStart = null;
        header.MouseMove += Header_MouseMove;
        header.MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };

        DragOver += OnDragOver;
        DragLeave += (_, _) => ResetBorder();
        Drop += OnDrop;

        ApplySpan();
        // A widget that hides itself (the Night Shift hero without Night Shift) takes its frame with it.
        Visibility = widget.Visibility;
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(UIElement))
            .AddValueChanged(widget, (_, _) => Visibility = widget.Visibility);
        widget.CardImageChanged += ApplyCardImage;
        ApplyCardImage();
    }

    /// <summary>Shows the widget's picture across the whole card, darkened toward the bottom, with light text.</summary>
    void ApplyCardImage()
    {
        if (Widget.CardImage is not { } img)
        {
            if (Widget.Frameless) Background = Brushes.Transparent;
            else SetResourceReference(BackgroundProperty, "SurfaceBrush");
            Resources.Remove("TextBrush");
            Resources.Remove("SubTextBrush");
            return;
        }
        double w = Math.Max(1, img.Width), h = Math.Max(1, img.Height);
        var box = new Rect(0, 0, w, h);
        var scrim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, 0, 0, 0), 0));
        scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, 0, 0, 0), 0.45));
        scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0, 0, 0), 1));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new ImageDrawing(img, box));
        drawing.Children.Add(new GeometryDrawing(scrim, null, new RectangleGeometry(box)));
        var brush = new DrawingBrush(drawing) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        Background = brush;
        Resources["TextBrush"] = Brushes.White;
        Resources["SubTextBrush"] = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF));
    }

    string TitleText => Config.Settings.TryGetValue("_title", out var t) && !string.IsNullOrWhiteSpace(t) ? t : Info.Title;

    /// <summary>A panel's 1px line; frameless widgets keep an invisible one so the drop highlight still has somewhere to show.</summary>
    void ResetBorder()
    {
        if (Widget.Frameless) BorderBrush = Brushes.Transparent;
        else SetResourceReference(BorderBrushProperty, "LineBrush");
    }

    void ApplySpan()
    {
        if (Widget.FullWidth)
        {
            GridPackPanel.SetColSpan(this, 0);
            GridPackPanel.SetRowSpan(this, 1);
            return;
        }
        var s = WidgetSize.Of(Config.Size);
        GridPackPanel.SetColSpan(this, s.Cols);
        GridPackPanel.SetRowSpan(this, s.Rows);
    }

    void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point p || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(this) - p;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
        _dragStart = null;
        Opacity = 0.5;
        try { DragDrop.DoDragDrop(this, new DataObject(typeof(WidgetHost), this), DragDropEffects.Move); }
        finally { Opacity = 1; }
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        var src = e.Data.GetData(typeof(WidgetHost)) as WidgetHost;
        if (src == null || src == this) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        e.Effects = DragDropEffects.Move;
        SetResourceReference(BorderBrushProperty, "AccentBrush");
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        ResetBorder();
        if (e.Data.GetData(typeof(WidgetHost)) is WidgetHost src && src != this)
            ReorderRequested?.Invoke(src, this);
        e.Handled = true;
    }

    void ShowMenu()
    {
        var cm = new ContextMenu { PlacementTarget = _menuBtn, Placement = PlacementMode.Bottom };
        foreach (var item in Widget.GetMenuItems()) cm.Items.Add(item);
        if (cm.Items.Count > 0) cm.Items.Add(new Separator());

        if (Widget.ShowTitle)
            cm.Items.Add(Ui.Item("Rename…", Rename));
        foreach (var s in Widget.FullWidth ? Array.Empty<WidgetSize>() : WidgetSize.All)
        {
            var size = s;
            cm.Items.Add(Ui.Item(size.Label, () =>
            {
                Config.Size = size.Key;
                ApplySpan();
                Widget.OnSizeChanged();
                ConfigService.Save();
            }, Config.Size == size.Key));
        }
        if (!Widget.FullWidth) cm.Items.Add(new Separator());
        cm.Items.Add(Ui.Item("Remove widget", () => RemoveRequested?.Invoke(this)));

        _menuOpen = true;
        cm.Closed += (_, _) => { _menuOpen = false; if (!IsMouseOver) _menuBtn.Opacity = 0; };
        cm.IsOpen = true;
    }

    void Rename()
    {
        var name = HubDialog.Prompt(Ui.OwnerOf(this), "Rename widget", "Leave empty to use the default name.", TitleText);
        if (name == null) return;
        Config.Settings["_title"] = name.Trim();
        if (_title != null) _title.Text = TitleText;
        ConfigService.Save();
    }
}
