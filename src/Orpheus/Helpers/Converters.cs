using System.Globalization;
using System.Windows.Data;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Helpers;

public class AppIconConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AppEntry a ? IconService.GetIcon(a) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
