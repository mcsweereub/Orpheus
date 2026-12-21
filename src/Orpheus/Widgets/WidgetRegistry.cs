namespace Orpheus.Widgets;

public record WidgetInfo(string Type, string Title, string Glyph, string Description, string DefaultSize, Func<WidgetBase> Create);

/// <summary>Every widget available in "Add widget". Add new mini-apps here.</summary>
public static class WidgetRegistry
{
    public static readonly IReadOnlyList<WidgetInfo> All = new[]
    {
        // Full-width bands (the Instrument dashboard). Size "Full" is fixed for these.
        new WidgetInfo("header", "Clock & Places", "\uE823", "Date, greeting and a big clock, with other places' times beside it.", "Full", () => new HeaderBand()),
        new WidgetInfo("nightshift", "Night Shift", "\uE708", "What Night Shift is working on, and your Claude usage. Shows once the Night Shift module is added.", "Full", () => new NightShiftHero()),
        new WidgetInfo("keynumbers", "Key Numbers", "\uE9D2", "A strip of the numbers that matter: an exchange rate, markets, CPU and memory, with trend lines.", "Full", () => new KeyNumbersBand()),
        new WidgetInfo("modulechips", "Module Chips", "\uE74C", "Every hub module as a chip with its state; click one to open it.", "Full", () => new ModuleChipsBand()),
        new WidgetInfo("clock", "Clock", "", "Time, date and a greeting.", "Wide", () => new ClockWidget()),
        new WidgetInfo("quicklaunch", "Quick Launch", "", "Your pinned, recent or most-used apps.", "Wide", () => new QuickLaunchWidget()),
        new WidgetInfo("search", "Web Search", "", "Search the web straight from the dashboard.", "Wide", () => new SearchWidget()),
        new WidgetInfo("calendar", "Calendar", "", "This month at a glance.", "Large", () => new CalendarWidget()),
        new WidgetInfo("weather", "Weather", "", "Current conditions and forecast.", "Small", () => new WeatherWidget()),
        new WidgetInfo("currency", "Exchange Rates", "\uE8C7", "Currency pairs like NZD → GBP with a trend line and converter.", "Wide", () => new CurrencyWidget()),
        new WidgetInfo("speedtest", "Speed Test", "\uEC05", "Internet download, upload and latency, with history.", "Wide", () => new SpeedTestWidget()),
        new WidgetInfo("markets", "Markets", "", "S&P 500 and gold (or any Yahoo Finance symbol) with a trend line.", "Wide", () => new MarketsWidget()),
        new WidgetInfo("worldtime", "NZ ↔ UK Time", "", "Two time zones side by side, with good times to call.", "Wide", () => new WorldTimeWidget()),
        new WidgetInfo("sun", "Daylight", "", "Sunrise, sunset and daylight left, worked out on your PC.", "Small", () => new SunWidget()),
        new WidgetInfo("air", "Air & Pollen", "", "Air quality and today's pollen for your location.", "Small", () => new AirQualityWidget()),
        new WidgetInfo("deals", "Flight Deals", "", "The best current deals from your Dealer module.", "Tall", () => new DealsWidget()),
        new WidgetInfo("security", "Security", "", "Your PC's security at a glance, from the Guardian module.", "Small", () => new SecurityWidget()),
        new WidgetInfo("modules", "Module Status", "", "Your hub modules: running or not, with start and stop.", "Small", () => new ModuleStatusWidget()),
        new WidgetInfo("ports", "Docker & Ports", "", "Running containers and the ports programs are listening on.", "Tall", () => new PortsWidget()),
        new WidgetInfo("lights", "Smart Lights", "", "Calex / Smart Life bulbs on your Wi-Fi: on, off, brightness and colour.", "Tall", () => new LightsWidget()),
        new WidgetInfo("system", "System Monitor", "", "CPU, memory and disk usage.", "Small", () => new SystemWidget()),
        new WidgetInfo("notes", "Notes", "", "A scratchpad that saves as you type.", "Tall", () => new NotesWidget()),
        new WidgetInfo("todo", "To-Do", "", "A simple checklist.", "Tall", () => new TodoWidget()),
        new WidgetInfo("countdown", "Countdown", "", "Days until an event.", "Small", () => new CountdownWidget()),
    };

    public static WidgetInfo? Find(string type) => All.FirstOrDefault(w => w.Type == type);
}
