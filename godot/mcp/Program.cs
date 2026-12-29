using System.Reflection;
using Pixapillars.Agents;
using Pixapillars.Library;

// Agents start this program and talk to it over its input and output. It only
// passes on what they ask to the open app, which decides about all of it.
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0";
var patience = TimeSpan.FromMinutes(2);
var server = new McpServer(version, AgentTools.All, async (call, cancel) =>
{
    using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
    waiting.CancelAfter(patience);
    try
    {
        return await AgentLine.CallAsync(AgentWire.SocketFor(AppPaths.Create().Root), call, waiting.Token);
    }
    catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
    {
        throw new AgentException("Pixapillars took too long to answer. Look at the shot to see whether something was done.");
    }
});
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
try
{
    await server.RunAsync(input, output);
}
catch (IOException)
{
    // The agent is gone.
}
