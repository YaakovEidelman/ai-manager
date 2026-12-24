using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;

namespace AiManager.Services;

public sealed record WhisperModelOption(
    string Id,
    string Label,
    string FileName,
    string SizeLabel,
    string DownloadUrl,
    bool IsEnglishOnly);

public interface IVoiceTranscriptionService : IDisposable
{
    bool IsModelDownloaded(string modelId);
    string GetModelPath(string modelId);
    Task EnsureModelDownloadedAsync(string modelId, IProgress<double>? progress, CancellationToken ct);
    Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct);
}

public sealed partial class WhisperVoiceService : IVoiceTranscriptionService
{
    public const string DefaultModelId = "base.en";

    private const string BaseDownloadUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    private const string DefaultTechnicalPrompt =
        "Claude Code, software engineering, git, JSON, TypeScript, C#, Python, API, terminal, refactor, pull request, commit.";

    private const int MinSpeechSamples = 4000;
    private const short MinPeakAmplitude = 180;

    public static IReadOnlyList<WhisperModelOption> AvailableModels { get; } =
    [
        new("tiny.en", "Fast (tiny.en)", "ggml-tiny.en.bin", "75 MB", $"{BaseDownloadUrl}ggml-tiny.en.bin", true),
        new("base.en", "Balanced (base.en)", "ggml-base.en.bin", "142 MB", $"{BaseDownloadUrl}ggml-base.en.bin", true),
        new("small.en", "Accurate (small.en)", "ggml-small.en.bin", "466 MB", $"{BaseDownloadUrl}ggml-small.en.bin", true),
        new("base", "Multilingual (base)", "ggml-base.bin", "142 MB", $"{BaseDownloadUrl}ggml-base.bin", false)
    ];

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    private readonly string _modelsDirectory;
    private readonly SemaphoreSlim _factoryLock = new(1, 1);
    private readonly SemaphoreSlim _downloadLock = new(1, 1);
    private WhisperFactory? _factory;
    private string? _loadedModelId;
    private bool _disposed;

    public WhisperVoiceService(string? modelsDirectoryOverride = null)
    {
        _modelsDirectory = string.IsNullOrWhiteSpace(modelsDirectoryOverride)
            ? PlatformPaths.GetWhisperModelsDirectory()
            : modelsDirectoryOverride;
    }

    public static WhisperModelOption ResolveModel(string? modelId)
    {
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            var trimmed = modelId.Trim();
            foreach (var option in AvailableModels)
            {
                if (string.Equals(option.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return option;
                }
            }
        }

        return AvailableModels[1];
    }

    public bool IsModelDownloaded(string modelId)
    {
        var path = GetModelPath(modelId);
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 1024 * 1024;
        }
        catch
        {
            return false;
        }
    }

    public string GetModelPath(string modelId)
    {
        var option = ResolveModel(modelId);
        return Path.Combine(_modelsDirectory, option.FileName);
    }

    public async Task EnsureModelDownloadedAsync(string modelId, IProgress<double>? progress, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var option = ResolveModel(modelId);
        if (IsModelDownloaded(option.Id))
        {
            progress?.Report(100);
            return;
        }

        await _downloadLock.WaitAsync(ct).ConfigureAwait(false);
        string? tmpPath = null;
        try
        {
            if (IsModelDownloaded(option.Id))
            {
                progress?.Report(100);
                return;
            }

            Directory.CreateDirectory(_modelsDirectory);
            var targetPath = Path.Combine(_modelsDirectory, option.FileName);
            tmpPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

            using var response = await SharedHttpClient.GetAsync(
                option.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var destination = File.Create(tmpPath))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;
                var lastReportedPct = -1.0;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (totalBytes is > 0)
                    {
                        var pct = Math.Clamp(received * 100.0 / totalBytes.Value, 0, 100);
                        if (pct - lastReportedPct >= 0.5 || pct >= 100)
                        {
                            lastReportedPct = pct;
                            progress?.Report(pct);
                        }
                    }
                }
            }

            File.Move(tmpPath, targetPath, overwrite: true);
            tmpPath = null;
            progress?.Report(100);
        }
        finally
        {
            if (tmpPath is not null)
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch
                {
                }
            }

            _downloadLock.Release();
        }
    }

    public async Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (pcm16kMono.Length < MinSpeechSamples)
        {
            return string.Empty;
        }

        short peak = 0;
        for (var i = 0; i < pcm16kMono.Length; i++)
        {
            var abs = pcm16kMono[i] == short.MinValue ? short.MaxValue : Math.Abs(pcm16kMono[i]);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        if (peak < MinPeakAmplitude)
        {
            return string.Empty;
        }

        var option = ResolveModel(modelId);
        if (!IsModelDownloaded(option.Id))
        {
            throw new FileNotFoundException($"speech model {option.Id} is not downloaded yet", GetModelPath(option.Id));
        }

        var samples = new float[pcm16kMono.Length];
        for (var i = 0; i < pcm16kMono.Length; i++)
        {
            samples[i] = pcm16kMono[i] / 32768f;
        }

        await _factoryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is null || !string.Equals(_loadedModelId, option.Id, StringComparison.OrdinalIgnoreCase))
            {
                _factory?.Dispose();
                _factory = WhisperFactory.FromPath(GetModelPath(option.Id));
                _loadedModelId = option.Id;
            }

            var prompt = string.IsNullOrWhiteSpace(contextPrompt)
                ? DefaultTechnicalPrompt
                : $"{DefaultTechnicalPrompt} Project: {contextPrompt.Trim()}.";

            var builder = _factory.CreateBuilder()
                .WithLanguage(option.IsEnglishOnly ? "en" : "auto")
                .WithPrompt(prompt)
                .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8));

            await using var processor = builder.Build();
            var sb = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(' ');
                    }

                    sb.Append(segment.Text.Trim());
                }
            }

            return CleanTranscript(sb.ToString());
        }
        finally
        {
            _factoryLock.Release();
        }
    }

    public static string CleanTranscript(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = BracketArtifactRegex().Replace(raw, " ");
        cleaned = ParenArtifactRegex().Replace(cleaned, " ");
        cleaned = MultiWhitespaceRegex().Replace(cleaned, " ");
        return cleaned.Trim();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _factory?.Dispose();
        _factory = null;
        _factoryLock.Dispose();
        _downloadLock.Dispose();
    }

    [GeneratedRegex(@"\[(?:BLANK_AUDIO|MUSIC|SILENCE|APPLAUSE|LAUGHTER|INAUDIBLE|NOISE|SOUND|BREATHING|COUGH|SIGH|FOREIGN)\]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketArtifactRegex();

    [GeneratedRegex(@"\((?:silence|inaudible|music|applause|laughter|background noise|no speech|blank audio)\)", RegexOptions.IgnoreCase)]
    private static partial Regex ParenArtifactRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}
