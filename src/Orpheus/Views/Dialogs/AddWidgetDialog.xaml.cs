using System.Windows;
using System.Windows.Controls;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Dialogs;

public partial class AddWidgetDialog : Window
{
    public WidgetInfo? Picked { get; private set; }

    public AddWidgetDialog()
    {
        InitializeComponent();
        ThemeService.Attach(this);
        List.ItemsSource = WidgetRegistry.All;
    }

    void Pick_Click(object sender, RoutedEventArgs e)
    {
        Picked = (sender as Button)?.Tag as WidgetInfo;
        DialogResult = Picked != null;
    }
}
