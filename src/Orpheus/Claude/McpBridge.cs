using System.IO;
using System.IO.Pipes;

namespace Orpheus.Claude;

/// <summary>
/// "Orpheus.exe --mcp-bridge": the stdio MCP server Claude Code starts. It holds no logic or secrets;
/// it just relays bytes between Claude Code (stdin/stdout) and the running Orpheus's named pipe.
/// </summary>
public static class McpBridge
{
    public static async Task<int> RunAsync(string? session, bool quick)
    {
        using var pipe = new NamedPipeClientStream(".", HubMcpServer.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(5000); }
        catch
        {
            await Console.Error.WriteLineAsync("Orpheus isn't running, so its tools aren't available. Open Orpheus and start the chat from there.");
            return 1;
        }

        // First say which conversation this is for: it decides which project's sessions the tools can read.
        if (session != null)
            await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { orpheus_session = session, quick }) + "\n"));

        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        var up = stdin.CopyToAsync(pipe);
        var down = pipe.CopyToAsync(stdout);
        await Task.WhenAny(up, down); // either side closing ends the bridge
        return 0;
    }
}
