#if DEBUG
using System.Diagnostics;
using System.IO;

namespace Orpheus.Services;

/// <summary>The scratch data folder of a Debug test run. Kept apart from ConfigService so tests can use it without loading settings.</summary>
internal static class ScratchData
{
    public const string EnvVar = "ORPHEUS_DATA";

    /// <summary>The full path from --data &lt;folder&gt;, else from ORPHEUS_DATA, else null (a normal run).</summary>
    public static string? Resolve(string[] args, string? variable)
    {
        int i = Array.IndexOf(args, "--data");
        // A --data with nothing after it stops here, rather than quietly using the real settings.
        if (i >= 0) return i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : throw new ArgumentException("--data needs a folder.");
        return variable is { Length: > 0 } ? Path.GetFullPath(variable) : null;
    }

    /// <summary>
    /// Points a process we start (a module) at the same scratch folder, so it doesn't read your real settings.
    /// A normal run leaves its environment as it is.
    /// </summary>
    public static void PassTo(ProcessStartInfo psi, string? scratch)
    {
        if (scratch != null) psi.Environment[EnvVar] = scratch;
    }
}
#endif
