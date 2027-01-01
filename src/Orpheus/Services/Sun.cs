using System.Text.Json;
using System.Text.Json.Nodes;
using Orpheus.Widgets;

namespace Orpheus.Services;

/// <summary>Sunrise equation (NOAA-style approximation, within a minute or two). Times are in the PC's time zone.</summary>
static class Sun
{
    const double Rad = Math.PI / 180;

    /// <summary>Today's sun for a place (worked out here, no network), for the dashboard's panel. Times are this PC's clock.</summary>
    public static JsonNode Read(WidgetKit.Place p)
    {
        static long? Ms(DateTime? t) => t is { } d ? new DateTimeOffset(d).ToUnixTimeMilliseconds() : null;
        var today = DateTime.Today;
        var (rise, set) = Times(today, p.Lat, p.Lon, -0.833);
        var (rise2, set2) = Times(today.AddDays(1), p.Lat, p.Lon, -0.833);
        return JsonSerializer.SerializeToNode(new
        {
            place = p.Name, rise = Ms(rise), set = Ms(set), rise2 = Ms(rise2), set2 = Ms(set2),
            up = Altitude(DateTime.Now, p.Lat, p.Lon) > -0.833,
            // The sun's height through today, every half hour, for the curve.
            alt = Enumerable.Range(0, 49).Select(i => Math.Round(Altitude(today.AddMinutes(i * 30), p.Lat, p.Lon), 1)),
        })!;
    }

    /// <summary>When the sun's centre crosses the given altitude (−0.833° = sunrise/sunset) on that date.</summary>
    static (DateTime? Rise, DateTime? Set) Times(DateTime date, double lat, double lon, double altitude)
    {
        var noonUtc = new DateTime(date.Year, date.Month, date.Day, 12, 0, 0, DateTimeKind.Utc);
        double n = Math.Round((noonUtc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays);
        double jStar = n - lon / 360;
        double m = (357.5291 + 0.98560028 * jStar) % 360;
        double cEq = 1.9148 * Math.Sin(m * Rad) + 0.02 * Math.Sin(2 * m * Rad) + 0.0003 * Math.Sin(3 * m * Rad);
        double lambda = (m + cEq + 180 + 102.9372) % 360;
        double transit = jStar + 0.0053 * Math.Sin(m * Rad) - 0.0069 * Math.Sin(2 * lambda * Rad);
        double sinDec = Math.Sin(lambda * Rad) * Math.Sin(23.4397 * Rad);
        double cosDec = Math.Cos(Math.Asin(sinDec));
        double cosW = (Math.Sin(altitude * Rad) - Math.Sin(lat * Rad) * sinDec) / (Math.Cos(lat * Rad) * cosDec);
        if (cosW is < -1 or > 1) return (null, null);
        double w = Math.Acos(cosW) / Rad;
        DateTime ToLocal(double j) => new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(j).ToLocalTime();
        return (ToLocal(transit - w / 360), ToLocal(transit + w / 360));
    }

    /// <summary>The sun's altitude in degrees (rough).</summary>
    static double Altitude(DateTime local, double lat, double lon)
    {
        var utc = local.ToUniversalTime();
        double d = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays;
        double g = (357.529 + 0.98560028 * d) % 360, q = (280.459 + 0.98564736 * d) % 360;
        double l = q + 1.915 * Math.Sin(g * Rad) + 0.020 * Math.Sin(2 * g * Rad);
        double dec = Math.Asin(Math.Sin(23.439 * Rad) * Math.Sin(l * Rad));
        double ra = Math.Atan2(Math.Cos(23.439 * Rad) * Math.Sin(l * Rad), Math.Cos(l * Rad)) / Rad;
        double gmst = (18.697374558 + 24.06570982441908 * d) % 24;
        double ha = (gmst * 15 + lon - ra) * Rad;
        return Math.Asin(Math.Sin(lat * Rad) * Math.Sin(dec) + Math.Cos(lat * Rad) * Math.Cos(dec) * Math.Cos(ha)) / Rad;
    }
}
