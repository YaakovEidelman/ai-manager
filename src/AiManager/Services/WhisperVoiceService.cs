using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;
using Whisper.net.LibraryLoader;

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
    Task WarmUpModelAsync(string modelId, CancellationToken ct);
    Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct, bool fastLivePass = false);
}

public sealed partial class WhisperVoiceService : IVoiceTranscriptionService
{
    public const string DefaultModelId = "base.en";

    private const string BaseDownloadUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    private const string DefaultTechnicalPrompt =
        "Claude Code, software engineering, git, JSON, TypeScript, C#, Python, API, terminal, refactor, pull request, commit.";

    private const int MinFinalSpeechSamples = 4000;
    private const int MinLiveSpeechSamples = 6400;
    private const int MinPromptSamples = 16000;
    private const short MinPeakAmplitude = 260;
    private const double MinRmsAmplitude = 55.0;
    private const int SilenceWindowSamples = 4000;
    private const double SilenceRmsThreshold = 140.0;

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

    private static readonly object NativeLibraryConfigLock = new();
    private static bool _nativeLibraryConfigured;

    private readonly string _modelsDirectory;
    private readonly SemaphoreSlim _factoryLock = new(1, 1);
    private readonly SemaphoreSlim _downloadLock = new(1, 1);
    private WhisperFactory? _factory;
    private string? _loadedModelId;
    private int _disposed;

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

    public static bool HasSpeechEnergy(ReadOnlySpan<short> pcm, int minSamples = MinFinalSpeechSamples)
    {
        if (pcm.Length < minSamples)
        {
            return false;
        }

        short peak = 0;
        double sumSq = 0;
        for (var i = 0; i < pcm.Length; i++)
        {
            var value = pcm[i];
            var abs = value == short.MinValue ? short.MaxValue : Math.Abs(value);
            if (abs > peak)
            {
                peak = abs;
            }

            sumSq += (double)value * value;
        }

        if (peak < MinPeakAmplitude)
        {
            return false;
        }

        var rms = Math.Sqrt(sumSq / pcm.Length);
        return rms >= MinRmsAmplitude;
    }

    public static int FindTailSilenceSplitIndex(
        ReadOnlySpan<short> pcm,
        int windowStart,
        int minWindowSamples,
        int maxWindowSamples)
    {
        var activeLength = pcm.Length - windowStart;
        if (activeLength < minWindowSamples)
        {
            return -1;
        }

        var searchStart = windowStart + (activeLength >= maxWindowSamples ? activeLength / 2 : (int)(activeLength * 0.65));
        var searchEnd = pcm.Length - SilenceWindowSamples;
        if (searchEnd <= searchStart)
        {
            return activeLength >= maxWindowSamples ? windowStart + (activeLength * 3 / 4) : -1;
        }

        var bestSplit = -1;
        var lowestRms = double.MaxValue;
        const int step = 800;

        for (var idx = searchEnd; idx >= searchStart; idx -= step)
        {
            double sumSq = 0;
            for (var i = 0; i < SilenceWindowSamples; i++)
            {
                var s = pcm[idx + i];
                sumSq += (double)s * s;
            }

            var rms = Math.Sqrt(sumSq / SilenceWindowSamples);
            if (rms <= SilenceRmsThreshold)
            {
                return idx + (SilenceWindowSamples / 2);
            }

            if (rms < lowestRms)
            {
                lowestRms = rms;
                bestSplit = idx + (SilenceWindowSamples / 2);
            }
        }

        if (activeLength >= maxWindowSamples && bestSplit > windowStart)
        {
            return bestSplit;
        }

        return -1;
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
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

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
            long received = 0;
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var destination = File.Create(tmpPath))
            {
                var buffer = new byte[81920];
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

            if (totalBytes is > 0 && received < totalBytes.Value)
            {
                throw new IOException($"Incomplete model download ({received}/{totalBytes.Value} bytes).");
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

    public static void EnsureNativeLibraryConfigured()
    {
        lock (NativeLibraryConfigLock)
        {
            if (_nativeLibraryConfigured)
            {
                return;
            }

            var (platform, libraryFileName) = OperatingSystem.IsWindows()
                ? ("win", "whisper.dll")
                : OperatingSystem.IsMacOS()
                    ? ("macos", "libwhisper.dylib")
                    : ("linux", "libwhisper.so");

            var architecture = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                Architecture.Arm => "arm",
                _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            };

            var resolved = ResolveNativeLibraryPath(
                AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string,
                AppContext.BaseDirectory,
                Environment.ProcessPath,
                null,
                platform,
                architecture,
                libraryFileName,
                Path.PathSeparator);

            if (!string.IsNullOrWhiteSpace(resolved))
            {
                RuntimeOptions.LibraryPath = resolved;
            }

            _nativeLibraryConfigured = true;
        }
    }

    public static string? ResolveNativeLibraryPath(
        string? nativeDllSearchDirectories,
        string? baseDirectory,
        string? processPath,
        string? assemblyLocation,
        string platform,
        string architecture,
        string libraryFileName,
        char pathSeparator)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        void AddCandidate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var trimmed = raw.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length > 0 && seen.Add(trimmed))
            {
                candidates.Add(trimmed);
            }
        }

        if (!string.IsNullOrWhiteSpace(nativeDllSearchDirectories))
        {
            foreach (var entry in nativeDllSearchDirectories.Split(pathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddCandidate(entry);
            }
        }

        AddCandidate(baseDirectory);

        if (!string.IsNullOrWhiteSpace(processPath))
        {
            AddCandidate(Path.GetDirectoryName(processPath));
        }

        if (!string.IsNullOrWhiteSpace(assemblyLocation))
        {
            AddCandidate(Path.GetDirectoryName(assemblyLocation));
        }

        var rid = $"{platform}-{architecture}";
        string[] subfolders =
        [
            Path.Combine("runtimes", rid),
            Path.Combine("runtimes", "cuda", rid),
            Path.Combine("runtimes", "cuda12", rid),
            Path.Combine("runtimes", "vulkan", rid),
            Path.Combine("runtimes", "coreml", rid),
            Path.Combine("runtimes", "openvino", rid),
            Path.Combine("runtimes", "noavx", rid)
        ];

        foreach (var dir in candidates)
        {
            foreach (var subfolder in subfolders)
            {
                var candidateLib = Path.Combine(dir, subfolder, libraryFileName);
                if (File.Exists(candidateLib))
                {
                    return Path.Combine(dir, "whisper");
                }
            }
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WhisperFactory CreateFactory(string modelPath) => WhisperFactory.FromPath(modelPath);

    public async Task WarmUpModelAsync(string modelId, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var option = ResolveModel(modelId);
        if (!IsModelDownloaded(option.Id))
        {
            return;
        }

        await _factoryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is null || !string.Equals(_loadedModelId, option.Id, StringComparison.OrdinalIgnoreCase))
            {
                _factory?.Dispose();
                _factory = null;
                _loadedModelId = null;
                EnsureNativeLibraryConfigured();
                _factory = CreateFactory(GetModelPath(option.Id));
                _loadedModelId = option.Id;
            }
        }
        finally
        {
            _factoryLock.Release();
        }
    }

    public async Task<string> TranscribeAsync(
        short[] pcm16kMono,
        string modelId,
        string? contextPrompt,
        CancellationToken ct,
        bool fastLivePass = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var minSamples = fastLivePass ? MinLiveSpeechSamples : MinFinalSpeechSamples;
        if (!HasSpeechEnergy(pcm16kMono, minSamples))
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
                _factory = null;
                _loadedModelId = null;
                EnsureNativeLibraryConfigured();
                _factory = CreateFactory(GetModelPath(option.Id));
                _loadedModelId = option.Id;
            }

            var builder = _factory.CreateBuilder()
                .WithLanguage(option.IsEnglishOnly ? "en" : "auto")
                .WithGreedySamplingStrategy(_ => { })
                .WithTemperature(0f)
                .WithNoSpeechThreshold(0.6f)
                .WithPrintTimestamps(false)
                .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 4, 12));

            if (fastLivePass)
            {
                builder = builder
                    .WithSingleSegment()
                    .WithNoContext();
            }

            string? usedPrompt = null;
            if (pcm16kMono.Length >= MinPromptSamples)
            {
                usedPrompt = string.IsNullOrWhiteSpace(contextPrompt)
                    ? DefaultTechnicalPrompt
                    : $"{DefaultTechnicalPrompt} Project: {contextPrompt.Trim()}.";
                builder = builder.WithPrompt(usedPrompt);
            }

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

            var cleaned = CleanTranscript(sb.ToString());
            if (usedPrompt is not null && IsPromptEcho(cleaned, usedPrompt))
            {
                return string.Empty;
            }

            return cleaned;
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

    private static bool IsPromptEcho(string text, string prompt)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalizedText = text.Trim().TrimEnd('.', ',');
        return string.Equals(normalizedText, prompt.Trim().TrimEnd('.', ','), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(normalizedText, DefaultTechnicalPrompt.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _factoryLock.Wait();
        try
        {
            _factory?.Dispose();
            _factory = null;
            _loadedModelId = null;
        }
        finally
        {
            _factoryLock.Release();
        }
    }

    [GeneratedRegex(@"\[(?:BLANK_AUDIO|MUSIC|SILENCE|APPLAUSE|LAUGHTER|INAUDIBLE|NOISE|SOUND|BREATHING|COUGH|SIGH|FOREIGN)\]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketArtifactRegex();

    [GeneratedRegex(@"\((?:silence|inaudible|music|applause|laughter|background noise|no speech|blank audio)\)", RegexOptions.IgnoreCase)]
    private static partial Regex ParenArtifactRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}
