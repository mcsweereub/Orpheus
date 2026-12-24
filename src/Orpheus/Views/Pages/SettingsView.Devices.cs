using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Link;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Pages;

// Settings → Devices: what's on your Tailscale network, and the phones paired with Night Shift. Orpheus Link comes after (SettingsView.Link.cs).
public partial class SettingsView
{
    StackPanel _deviceList = null!, _phoneList = null!;
    int _deviceAsk;

    void BuildDevices()
    {
        var card = AddCard(DevicesPanel, "On your network");
        ((FrameworkElement)DevicesPanel.Children[0]).Margin = new Thickness(0, 0, 0, 12);
        _deviceList = new StackPanel();
        card.Children.Add(_deviceList);
        var manage = new WrapPanel();
        var admin = new Button { Content = "Manage in Tailscale", ToolTip = "Opens Tailscale's page in your browser, where you add, rename or remove devices" };
        admin.Click += (_, _) => OpenLink("https://login.tailscale.com/admin/machines");
        manage.Children.Add(admin);
        card.Children.Add(manage);
        var phones = AddCard(DevicesPanel, "Phones paired with Night Shift");
        _phoneList = new StackPanel();
        phones.Children.Add(_phoneList);
    }

    async void RefreshDevices()
    {
        int ask = ++_deviceAsk;
        if (_deviceList.Children.Count == 0) _deviceList.Children.Add(ItemRow(null, "Looking…", ""));
        RefreshPhones();
        var found = await Tailscale.Devices();
        if (ask == _deviceAsk) ShowDevices(found);
    }

    internal void ShowDevices(IReadOnlyList<Device> found)
    {
        _deviceList.Children.Clear();
        if (found.Count == 0)
        {
            _deviceList.Children.Add(Tailscale.Installed
                ? ItemRow("OffBrush", "Tailscale isn't connected", "Turn it on from its icon beside the clock to see your devices.")
                : ItemRow("OffBrush", "Tailscale isn't installed", "It joins your own PCs and phones privately, wherever they are.", SmallButton("Set up…", () => ShowSection("Setup"))));
            return;
        }
        var paired = LinkService.Node.Peers;
        foreach (var d in found)
        {
            var state = d.IsThis ? "This PC" : d.Online ? "Online" : d.LastSeen is { } at ? "Last seen " + Ago(at) : "Offline";
            var link = !d.IsThis && paired.Any(p => p.Address.Split(':')[0] == d.Address) ? "shares data with this PC" : "";
            _deviceList.Children.Add(ItemRow(d.Online || d.IsThis ? "SuccessBrush" : "OffBrush", d.Name, string.Join(" · ", new[] { state, d.Os, d.Address, link }.Where(x => x.Length > 0))));
        }
    }

    async void RefreshPhones()
    {
        if (ModuleManager.Find("nightshift") is not { State: ModuleState.Running } host)
        {
            ShowPhones(null, null);
            return;
        }
        try { ShowPhones(host, JsonNode.Parse(await ModuleApi.GetAsync(host, "/api/phone"))?["devices"] as JsonArray); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { ShowPhones(null, null); }
    }

    internal void ShowPhones(ModuleHost? host, JsonArray? phones)
    {
        _phoneList.Children.Clear();
        if (phones == null) { _phoneList.Children.Add(Hint("Start Night Shift to see them.")); return; }
        if (phones.Count == 0) _phoneList.Children.Add(ItemRow(null, "None yet", "To add one, open Night Shift, then Settings, and pair it with the code shown there."));
        foreach (var p in phones)
        {
            long id = (long?)p?["id"] ?? 0;
            var name = (string?)p?["name"] is { Length: > 0 } n ? n : "Phone";
            long seen = (long?)p?["last_seen"] ?? 0;
            var remove = SmallButton("Remove", async () =>
            {
                if (host == null || !HubDialog.Confirm(Window.GetWindow(this), $"Remove {name}?", "It can't open Night Shift any more until you pair it again.", "Remove")) return;
                try { await ModuleApi.DeleteAsync(host, $"/api/phone/devices/{id}"); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Tell("Couldn't remove it", "Night Shift didn't answer. Try again in a moment."); }
                RefreshPhones();
            });
            _phoneList.Children.Add(ItemRow(null, name, seen > 0 ? "Last used " + Ago(DateTimeOffset.FromUnixTimeSeconds(seen).UtcDateTime) : "Not used yet", remove));
        }
    }
}
