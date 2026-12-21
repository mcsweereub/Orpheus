using Orpheus.Services;

namespace Orpheus.LocalAi;

/// <summary>Sorting models into Efficient and Uncensored, a short note on each, and whether it fits in memory.</summary>
public static class LocalModels
{
    /// <summary>Raised when Settings pulls or removes a model, or changes the address, so the page looks again.</summary>
    public static event Action? Changed;
    public static void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// Abliterated ("uncensored") models: refusals removed. Same rule as Night Shift's local worker:
    /// huihui_ai/* and names containing "abliterat" or "uncensored".
    /// </summary>
    public static bool IsUncensored(string name)
    {
        var n = name.ToLowerInvariant();
        return n.StartsWith("huihui_ai/") || n.Contains("abliterat") || n.Contains("uncensored");
    }

    /// <summary>
    /// Room a chat needs on top of the model's own size (the context cache and Ollama itself). An estimate:
    /// at 8k context a small model's cache is well under 1 GB, but other apps' use moves while you chat.
    /// </summary>
    public const long ChatHeadroom = 1L << 30;

    public static string Gb(long bytes) => bytes <= 0 ? "?" : $"{bytes / 1e9:0.0} GB";

    /// <summary>Free RAM in bytes, or 0 if unknown.</summary>
    public static long FreeRam() => MemoryWatch.Now() is { } m ? m.FreeMb << 20 : 0;

    public static bool Fits(OllamaModel m, long free, bool loaded) => loaded || free <= 0 || m.Size + ChatHeadroom <= free;

    // Notes for the models on this laptop, from claude-config research/local-models-unattended-work.md (Dec 2026).
    static readonly (string Prefix, string Note)[] Notes =
    {
        ("qwen3.5:4b", "Fastest all-rounder here; fine for short answers, labels and summaries. Don't trust it for facts."),
        ("qwen3.5:9b", "Smarter than the 4B, about half the speed."),
        ("gemma4:e4b", "Small Gemma; guesses less than Qwen and writes well. Good for drafts."),
        ("gemma4:26b", "Mixture of experts (about 4B active): the smartest that runs here and still quick, but needs ~17 GB free."),
        ("gemma4:12b", "Dense 12B: careful but slow on a CPU."),
        ("gpt-oss:20b", "Mixture of experts (3.6B active): good reasoning, text only."),
        ("huihui_ai/qwen3.5-abliterated:9b", "Qwen 3.5 9B with refusals removed. Measured less accurate, and the slowest writer here (~7 tokens/s)."),
        ("huihui_ai/qwen3-abliterated:4b", "Small Qwen 3 with refusals removed; the quickest uncensored model."),
        ("huihui_ai/gemma-4-abliterated:12b", "Gemma 4 12B with refusals removed; slow on a CPU."),
        ("huihui_ai/qwen3-abliterated:16b", "Mixture of experts with refusals removed; fills most of the RAM."),
    };

    public static string Note(OllamaModel m)
    {
        var known = Notes.FirstOrDefault(n => m.Name.StartsWith(n.Prefix, StringComparison.OrdinalIgnoreCase)).Note;
        if (known != null) return known;
        var parts = new[] { m.Family, m.Params, m.Quant }.Where(p => p.Length > 0);
        var what = string.Join(" · ", parts);
        return IsUncensored(m.Name)
            ? "Refusals removed (abliterated): expect less accurate answers." + (what.Length > 0 ? " " + what : "")
            : what.Length > 0 ? what : "No notes for this model yet.";
    }

    /// <summary>The model to use when switching to a group: its default if installed, else the group's first.</summary>
    public static string? DefaultFor(bool uncensored, IReadOnlyList<OllamaModel> installed)
    {
        var s = ConfigService.Current.LocalAi;
        var want = uncensored ? s.DefaultUncensored : s.DefaultEfficient;
        var group = installed.Where(m => IsUncensored(m.Name) == uncensored).ToList();
        return group.FirstOrDefault(m => m.Name.Equals(want, StringComparison.OrdinalIgnoreCase))?.Name ?? group.FirstOrDefault()?.Name;
    }
}
