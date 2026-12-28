using System.Runtime.InteropServices;
using AiManager.Host;

if (ChatCommands.IsCommand(args.FirstOrDefault()))
{
    return await ChatCommands.RunAsync(args);
}

var socketPath = HostPaths.GetDefaultSocketPath();
for (var i = 0; i < args.Length - 1; i++)
{
    if (string.Equals(args[i], "--socket", StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(args[i + 1]))
    {
        socketPath = args[i + 1];
        break;
    }
}

await using var server = new AgentHostServer(socketPath);
try
{
    await server.StartAsync();
}
catch (InvalidOperationException)
{
    return 0;
}

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    _ = server.StopAsync();
};

PosixSignalRegistration? sigTerm = null;
if (!OperatingSystem.IsWindows())
{
    try
    {
        sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
        {
            ctx.Cancel = true;
            _ = server.StopAsync();
        });
    }
    catch
    {
    }
}

await server.ShutdownTask;
sigTerm?.Dispose();
return 0;
