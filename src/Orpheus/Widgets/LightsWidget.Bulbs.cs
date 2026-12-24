using System.Text.Json;
using Orpheus.Smart;

namespace Orpheus.Widgets;

/// <summary>Talking to the bulbs.</summary>
public partial class LightsWidget
{
    // ---------- talking to the bulbs ----------

    void PollAll()
    {
        foreach (var l in _lights) _ = PollAsync(l);
    }

    async Task PollAsync(Light l)
    {
        if (l.Device is not { } d || !await l.Gate.WaitAsync(0)) return;
        try
        {
            var dps = await Task.Run(() => TuyaLocal.QueryAsync(d, _life.Token));
            if (dps.Count == 0) throw new TimeoutException();
            foreach (var kv in dps) l.Dps[kv.Key] = kv.Value;
            l.Offline = false;
            l.Known = true;
        }
        catch (Exception) when (!_life.IsCancellationRequested)
        {
            l.Offline = true;
            _ = RediscoverAsync();
        }
        finally { l.Gate.Release(); }
        if (!_life.IsCancellationRequested && DateTime.Now - l.TouchedAt > TimeSpan.FromSeconds(2)) Update(l);
    }

    async Task ApplyAsync(Light l, Dictionary<string, object> dps)
    {
        // Show the change straight away; the bulb confirms a moment later.
        foreach (var (k, v) in dps) l.Dps[k] = JsonSerializer.SerializeToElement(v);
        l.TouchedAt = DateTime.Now;
        Update(l);
        if (l.Device is not { } d) return;
        await l.Gate.WaitAsync();
        try
        {
            var back = await Task.Run(() => TuyaLocal.SetAsync(d, dps, _life.Token));
            foreach (var kv in back) l.Dps[kv.Key] = kv.Value;
            l.Offline = false;
        }
        catch (Exception) when (!_life.IsCancellationRequested)
        {
            l.Offline = true;
            _ = RediscoverAsync();
        }
        finally { l.Gate.Release(); }
        if (!_life.IsCancellationRequested) Update(l);
    }

    Task SetPower(Light l, bool on) => ApplyAsync(l, new() { [l.DpSwitch] = on });

    Task SetBrightness(Light l, double b)
    {
        b = Math.Clamp(b, 0.01, 1);
        if (l.Mode == "colour" && l.Hsv is { } c) return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpColour] = l.ColourValue(c.H, c.S, b) });
        return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpBright] = l.BrightValue(b) });
    }

    Task SetSwatch(Light l, double? temp, double hue)
    {
        if (temp is { } t) return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpMode] = "white", [l.DpTemp] = l.TempValue(t) });
        double v = Math.Max(l.Brightness, 0.1);
        return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpMode] = "colour", [l.DpColour] = l.ColourValue(hue, 1, v) });
    }

    /// <summary>A bulb stopped answering: its address may have changed. Listen for broadcasts (at most every few minutes).</summary>
    async Task RediscoverAsync()
    {
        if (_discovering || DateTime.Now - _lastDiscovery < TimeSpan.FromMinutes(3)) return;
        _discovering = true;
        _lastDiscovery = DateTime.Now;
        try
        {
            var found = await TuyaDiscovery.ListenAsync(TimeSpan.FromSeconds(7), _life.Token);
            bool changed = false;
            foreach (var l in _lights)
                if (found.TryGetValue(l.Id, out var f) && (f.Ip != l.Ip || (f.Version > 0 && f.Version != l.Ver)))
                {
                    l.Ip = f.Ip;
                    if (f.Version > 0) l.Ver = f.Version;
                    changed = true;
                }
            if (changed) { Save(); PollAll(); }
        }
        catch (Exception) { }
        finally { _discovering = false; }
    }

    async Task DetectAsync(Light l)
    {
        var r = await Task.Run(() => TuyaLocal.DetectAsync(l.Id, l.Key, l.Ip, _life.Token));
        if (r is { } ok)
        {
            l.Ver = ok.Version;
            foreach (var kv in ok.Dps) l.Dps[kv.Key] = kv.Value;
            l.Known = true;
            l.Offline = false;
            Save();
        }
        else l.Offline = true;
        Update(l);
    }
}
