// Scratch folders exist only in Debug builds, so there is nothing to test in Release.
#if DEBUG
using System.Diagnostics;
using System.IO;
using Orpheus.Services;
using Xunit;

namespace Orpheus.Tests;

public class ScratchDataTests
{
    [Fact]
    public void Data_switch_reaches_a_started_process_as_ORPHEUS_DATA()
    {
        var scratch = ScratchData.Resolve(["Orpheus.exe", "--data", "scratch"], variable: null);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c set ORPHEUS_DATA")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };

        ScratchData.PassTo(psi, scratch);
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Equal("ORPHEUS_DATA=" + Path.GetFullPath("scratch"), output.Trim());
    }

    [Fact]
    public void A_normal_run_leaves_the_environment_alone()
    {
        var psi = new ProcessStartInfo("unused");
        psi.Environment["ORPHEUS_DATA"] = "already there";

        ScratchData.PassTo(psi, ScratchData.Resolve(["Orpheus.exe"], variable: ""));

        Assert.Equal("already there", psi.Environment["ORPHEUS_DATA"]);
    }

    [Fact]
    public void Data_switch_beats_the_variable_and_both_become_full_paths()
    {
        Assert.Equal(Path.GetFullPath("a"), ScratchData.Resolve(["x", "--data", "a"], "b"));
        Assert.Equal(Path.GetFullPath("b"), ScratchData.Resolve(["x"], "b"));
    }

    [Fact]
    public void Data_switch_without_a_folder_is_refused()
    {
        Assert.Throws<ArgumentException>(() => ScratchData.Resolve(["x", "--data"], "b"));
    }
}
#endif
