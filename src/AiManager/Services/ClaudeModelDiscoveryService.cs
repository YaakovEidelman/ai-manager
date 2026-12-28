using System.Diagnostics;
using System.Text;
using AiManager.Host;
using AiManager.Models;

namespace AiManager.Services;

public static class ClaudeModelDiscoveryService
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static Task<List<ModelOptionInfo>> FetchModelsAsync(
        string? claudePath,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default)
    {
        return FetchModelsFromCommandAsync(
            claudePath,
            [
                "-p",
                "--input-format", "stream-json",
                "--output-format", "stream-json",
                "--verbose",
                "--no-chrome",
                "--settings", """{"disableAllHooks":true,"terminalProgressBarEnabled":false}"""
            ],
            environment,
            DefaultTimeout,
            cancellationToken);
    }

    public static async Task<List<ModelOptionInfo>> FetchModelsFromCommandAsync(
        string? executablePath,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return [];
        }

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        HostedClaudeSession.SanitizeChildEnvironment(psi.Environment);
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                if (!string.IsNullOrWhiteSpace(key) &&
                    !string.Equals(key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    psi.Environment[key] = value;
                }
            }
        }

        psi.Environment.Remove("ANTHROPIC_API_KEY");

        Process? process = null;
        try
        {
            process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                return [];
            }

            process.BeginErrorReadLine();
            var effectiveTimeout = timeout ?? DefaultTimeout;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(effectiveTimeout);

            var initPayload = ClaudeProtocol.BuildInitializeRequest($"init_models_{Guid.NewGuid():N}");
            await process.StandardInput.WriteLineAsync(initPayload.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

            while (!timeoutCts.IsCancellationRequested)
            {
                var line = await process.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
                {
                    if (ev is AvailableModelsEvent modelsEv && modelsEv.Models.Count > 0)
                    {
                        return modelsEv.Models;
                    }
                }
            }
        }
        catch
        {
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch
                {
                }

                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }

                process.Dispose();
            }
        }

        return [];
    }
}
