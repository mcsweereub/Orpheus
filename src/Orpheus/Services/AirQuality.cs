using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orpheus.Widgets;

namespace Orpheus.Services;

/// <summary>Air quality (European AQI and pollutants) and pollen for a place (Open-Meteo, no key), for the dashboard's panel.</summary>
static class AirQuality
{
    static readonly (string Key, string Label)[] Pollens =
    {
        ("grass_pollen", "Grass"), ("birch_pollen", "Birch"), ("alder_pollen", "Alder"),
        ("olive_pollen", "Olive"), ("mugwort_pollen", "Mugwort"), ("ragweed_pollen", "Ragweed"),
    };

    public static async Task<JsonNode?> Read(WidgetKit.Place p)
    {
        string N(double v) => v.ToString(CultureInfo.InvariantCulture);
        var pollen = string.Join(",", Pollens.Select(x => x.Key));
        var n = JsonNode.Parse(await WidgetKit.Web.GetStringAsync("https://air-quality-api.open-meteo.com/v1/air-quality" +
            $"?latitude={N(p.Lat)}&longitude={N(p.Lon)}&current=european_aqi,pm2_5,pm10,ozone,nitrogen_dioxide&hourly={pollen},european_aqi&forecast_days=1&timezone=auto"));
        if (n?["current"] is not JsonObject cur) return null;
        double?[] Hours(string key) => (n["hourly"]?[key] as JsonArray)?.Select(v => (double?)v).ToArray() ?? [];
        return JsonSerializer.SerializeToNode(new
        {
            place = p.Name, aqi = (double?)cur["european_aqi"], pm25 = (double?)cur["pm2_5"], pm10 = (double?)cur["pm10"], o3 = (double?)cur["ozone"], no2 = (double?)cur["nitrogen_dioxide"],
            hours = Hours("european_aqi"),
            // Today's peak as one of five bands: grass sets people off at lower counts than tree pollen.
            pollen = Pollens.Select(x => (x.Label, x.Key, Peak: Hours(x.Key).Max())).Where(x => x.Peak != null)
                .Select(x => new { name = x.Label, peak = Math.Round(x.Peak!.Value, 1), band = PollenLevel(x.Key, x.Peak.Value).Label, fill = PollenLevel(x.Key, x.Peak.Value).Fill })
                .OrderByDescending(x => x.fill).ThenByDescending(x => x.peak),
        });
    }

    /// <summary>Rough pollen bands in grains/m³ (grass is more potent, so it gets lower thresholds).</summary>
    static (string Label, double Fill) PollenLevel(string key, double v)
    {
        double[] t = key == "grass_pollen" ? new[] { 1.0, 20, 50, 150 } : new[] { 1.0, 30, 100, 300 };
        return v < t[0] ? ("None", 0)
             : v < t[1] ? ("Low", 0.25)
             : v < t[2] ? ("Moderate", 0.5)
             : v < t[3] ? ("High", 0.75)
             : ("Very high", 1);
    }
}
