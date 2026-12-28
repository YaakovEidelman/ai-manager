using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AiManager.Services;

public interface IMicrophoneRecorder : IAsyncDisposable
{
    bool IsRecording { get; }
    event Action<float>? LevelChanged;
    Task StartAsync(CancellationToken ct = default);
    short[] GetSamplesSnapshot();
    Task<short[]> StopAsync(CancellationToken ct = default);
}

public sealed class PlatformMicrophoneRecorder : IMicrophoneRecorder
{
    private const int SampleRate = 16000;
    private const ushort Channels = 1;
    private const ushort BitsPerSample = 16;
    private const ushort BlockAlign = Channels * (BitsPerSample / 8);
    private const int AvgBytesPerSec = SampleRate * BlockAlign;

    private readonly object _stateLock = new();
    private readonly List<short> _samples = [];
    private IMicrophoneBackend? _backend;
    private bool _isRecording;
    private float _smoothedLevel;
    private int _disposed;

    public bool IsRecording
    {
        get
        {
            lock (_stateLock)
            {
                return _isRecording;
            }
        }
    }

    public event Action<float>? LevelChanged;

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        lock (_stateLock)
        {
            if (_isRecording)
            {
                return;
            }

            _samples.Clear();
            _smoothedLevel = 0f;
            _isRecording = true;
        }

        IMicrophoneBackend? backend = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                backend = new WindowsWaveInBackend(OnPcmChunk);
            }
            else
            {
                backend = new UnixProcessMicBackend(OnPcmChunk);
            }

            await backend.StartAsync(ct).ConfigureAwait(false);
            var keepRunning = false;
            lock (_stateLock)
            {
                if (_isRecording)
                {
                    _backend = backend;
                    keepRunning = true;
                }
            }

            if (!keepRunning)
            {
                await backend.StopAsync(CancellationToken.None).ConfigureAwait(false);
                await backend.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            lock (_stateLock)
            {
                _isRecording = false;
                _backend = null;
            }

            if (backend is not null)
            {
                await backend.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    public short[] GetSamplesSnapshot()
    {
        lock (_stateLock)
        {
            return _samples.Count == 0 ? [] : _samples.ToArray();
        }
    }

    public async Task<short[]> StopAsync(CancellationToken ct = default)
    {
        IMicrophoneBackend? backend;
        lock (_stateLock)
        {
            if (!_isRecording && _backend is null)
            {
                return [];
            }

            _isRecording = false;
            backend = _backend;
            _backend = null;
        }

        if (backend is not null)
        {
            await backend.StopAsync(ct).ConfigureAwait(false);
            await backend.DisposeAsync().ConfigureAwait(false);
        }

        short[] result;
        lock (_stateLock)
        {
            result = _samples.ToArray();
            _samples.Clear();
            _smoothedLevel = 0f;
        }

        LevelChanged?.Invoke(0f);
        return result;
    }

    private void OnPcmChunk(ReadOnlySpan<short> pcm)
    {
        if (pcm.IsEmpty)
        {
            return;
        }

        double sumSq = 0;
        for (var i = 0; i < pcm.Length; i++)
        {
            var s = pcm[i];
            sumSq += (double)s * s;
        }

        var rms = Math.Sqrt(sumSq / pcm.Length);
        var normalized = Math.Clamp((float)(rms / 32768.0 * 4.5), 0f, 1f);

        float levelToEmit;
        lock (_stateLock)
        {
            if (!_isRecording)
            {
                return;
            }

            for (var i = 0; i < pcm.Length; i++)
            {
                _samples.Add(pcm[i]);
            }

            _smoothedLevel = (_smoothedLevel * 0.45f) + (normalized * 0.55f);
            levelToEmit = _smoothedLevel;
        }

        LevelChanged?.Invoke(levelToEmit);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private interface IMicrophoneBackend : IAsyncDisposable
    {
        Task StartAsync(CancellationToken ct);
        Task StopAsync(CancellationToken ct);
    }

    private sealed class WindowsWaveInBackend : IMicrophoneBackend
    {
        private const uint WaveMapper = unchecked((uint)-1);
        private const uint CallbackEvent = 0x00050000;
        private const ushort WaveFormatPcm = 1;
        private const uint WhdrDone = 0x00000001;
        private const int BufferCount = 4;
        private const int BufferBytes = 1600;

        private readonly Action<ReadOnlySpan<short>> _onChunk;
        private readonly object _sync = new();
        private IntPtr _waveInHandle;
        private AutoResetEvent? _event;
        private Thread? _drainThread;
        private volatile bool _running;
        private BufferSlot[]? _slots;

        public WindowsWaveInBackend(Action<ReadOnlySpan<short>> onChunk)
        {
            _onChunk = onChunk;
        }

        public Task StartAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (waveInGetNumDevs() == 0)
            {
                throw new InvalidOperationException("no microphone input device found");
            }

            var format = new WaveFormatEx
            {
                FormatTag = WaveFormatPcm,
                Channels = Channels,
                SamplesPerSec = SampleRate,
                AvgBytesPerSec = AvgBytesPerSec,
                BlockAlign = BlockAlign,
                BitsPerSample = BitsPerSample,
                ExtraSize = 0
            };

            var evt = new AutoResetEvent(false);
            var openResult = waveInOpen(
                out var handle,
                WaveMapper,
                ref format,
                evt.SafeWaitHandle.DangerousGetHandle(),
                IntPtr.Zero,
                CallbackEvent);

            if (openResult != 0 || handle == IntPtr.Zero)
            {
                evt.Dispose();
                throw new InvalidOperationException($"could not open microphone (code {openResult})");
            }

            BufferSlot[]? slots = null;
            try
            {
                slots = new BufferSlot[BufferCount];
                var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
                for (var i = 0; i < BufferCount; i++)
                {
                    var data = new byte[BufferBytes];
                    var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
                    var headerPtr = Marshal.AllocHGlobal((int)headerSize);
                    var header = new WaveHdr
                    {
                        DataPtr = dataHandle.AddrOfPinnedObject(),
                        BufferLength = BufferBytes,
                        BytesRecorded = 0,
                        User = IntPtr.Zero,
                        Flags = 0,
                        Loops = 0,
                        Next = IntPtr.Zero,
                        Reserved = IntPtr.Zero
                    };
                    Marshal.StructureToPtr(header, headerPtr, false);

                    slots[i] = new BufferSlot(data, dataHandle, headerPtr);

                    var prep = waveInPrepareHeader(handle, headerPtr, headerSize);
                    if (prep != 0)
                    {
                        throw new InvalidOperationException($"microphone buffer prepare failed (code {prep})");
                    }

                    var add = waveInAddBuffer(handle, headerPtr, headerSize);
                    if (add != 0)
                    {
                        throw new InvalidOperationException($"microphone buffer enqueue failed (code {add})");
                    }
                }

                var startRes = waveInStart(handle);
                if (startRes != 0)
                {
                    throw new InvalidOperationException($"could not start microphone recording (code {startRes})");
                }

                lock (_sync)
                {
                    _waveInHandle = handle;
                    _event = evt;
                    _slots = slots;
                    _running = true;
                }

                var thread = new Thread(DrainLoop)
                {
                    IsBackground = true,
                    Name = "AiManager.MicDrain"
                };
                _drainThread = thread;
                thread.Start();
                return Task.CompletedTask;
            }
            catch
            {
                CleanupResources(handle, slots, evt);
                throw;
            }
        }

        private void DrainLoop()
        {
            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            var sampleScratch = new short[BufferBytes / 2];

            while (true)
            {
                AutoResetEvent? evt;
                IntPtr handle;
                BufferSlot[]? slots;
                lock (_sync)
                {
                    evt = _event;
                    handle = _waveInHandle;
                    slots = _slots;
                }

                if (evt is null || handle == IntPtr.Zero || slots is null)
                {
                    break;
                }

                var keepRunning = _running;
                FlushReadyBuffers(handle, slots, headerSize, sampleScratch, reEnqueue: keepRunning);
                if (!keepRunning)
                {
                    break;
                }

                evt.WaitOne(120);
            }
        }

        private void FlushReadyBuffers(
            IntPtr handle,
            BufferSlot[] slots,
            uint headerSize,
            short[] sampleScratch,
            bool reEnqueue)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                var header = Marshal.PtrToStructure<WaveHdr>(slot.HeaderPtr);
                if ((header.Flags & WhdrDone) == 0)
                {
                    continue;
                }

                var bytesRecorded = (int)Math.Min(header.BytesRecorded, (uint)slot.Data.Length);
                var sampleCount = bytesRecorded / 2;
                if (sampleCount > 0)
                {
                    Buffer.BlockCopy(slot.Data, 0, sampleScratch, 0, sampleCount * 2);
                    _onChunk(sampleScratch.AsSpan(0, sampleCount));
                }

                if (reEnqueue && _running)
                {
                    header.BytesRecorded = 0;
                    header.Flags &= ~WhdrDone;
                    Marshal.StructureToPtr(header, slot.HeaderPtr, false);
                    _ = waveInAddBuffer(handle, slot.HeaderPtr, headerSize);
                }
            }
        }

        public Task StopAsync(CancellationToken ct)
        {
            IntPtr handle;
            AutoResetEvent? evt;
            BufferSlot[]? slots;
            Thread? thread;

            lock (_sync)
            {
                _running = false;
                handle = _waveInHandle;
                evt = _event;
                slots = _slots;
                thread = _drainThread;
            }

            if (handle != IntPtr.Zero)
            {
                _ = waveInStop(handle);
                _ = waveInReset(handle);
            }

            evt?.Set();
            if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                thread.Join(1500);
            }

            lock (_sync)
            {
                _waveInHandle = IntPtr.Zero;
                _event = null;
                _slots = null;
                _drainThread = null;
            }

            CleanupResources(handle, slots, evt);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return new ValueTask(StopAsync(CancellationToken.None));
        }

        private static void CleanupResources(IntPtr handle, BufferSlot[]? slots, AutoResetEvent? evt)
        {
            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            if (handle != IntPtr.Zero && slots is not null)
            {
                for (var i = 0; i < slots.Length; i++)
                {
                    if (slots[i] is not null && slots[i].HeaderPtr != IntPtr.Zero)
                    {
                        _ = waveInUnprepareHeader(handle, slots[i].HeaderPtr, headerSize);
                    }
                }
            }

            if (handle != IntPtr.Zero)
            {
                _ = waveInClose(handle);
            }

            if (slots is not null)
            {
                for (var i = 0; i < slots.Length; i++)
                {
                    slots[i]?.Dispose();
                }
            }

            evt?.Dispose();
        }

        private sealed class BufferSlot : IDisposable
        {
            public byte[] Data { get; }
            private GCHandle _dataHandle;
            public IntPtr HeaderPtr { get; private set; }

            public BufferSlot(byte[] data, GCHandle dataHandle, IntPtr headerPtr)
            {
                Data = data;
                _dataHandle = dataHandle;
                HeaderPtr = headerPtr;
            }

            public void Dispose()
            {
                if (HeaderPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(HeaderPtr);
                    HeaderPtr = IntPtr.Zero;
                }

                if (_dataHandle.IsAllocated)
                {
                    _dataHandle.Free();
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatEx
        {
            public ushort FormatTag;
            public ushort Channels;
            public uint SamplesPerSec;
            public uint AvgBytesPerSec;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHdr
        {
            public IntPtr DataPtr;
            public uint BufferLength;
            public uint BytesRecorded;
            public IntPtr User;
            public uint Flags;
            public uint Loops;
            public IntPtr Next;
            public IntPtr Reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll")]
        private static extern uint waveInOpen(
            out IntPtr hWaveIn,
            uint uDeviceID,
            ref WaveFormatEx lpFormat,
            IntPtr dwCallback,
            IntPtr dwInstance,
            uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveInPrepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, uint uSize);

        [DllImport("winmm.dll")]
        private static extern uint waveInUnprepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, uint uSize);

        [DllImport("winmm.dll")]
        private static extern uint waveInAddBuffer(IntPtr hWaveIn, IntPtr lpWaveInHdr, uint uSize);

        [DllImport("winmm.dll")]
        private static extern uint waveInStart(IntPtr hWaveIn);

        [DllImport("winmm.dll")]
        private static extern uint waveInStop(IntPtr hWaveIn);

        [DllImport("winmm.dll")]
        private static extern uint waveInReset(IntPtr hWaveIn);

        [DllImport("winmm.dll")]
        private static extern uint waveInClose(IntPtr hWaveIn);
    }

    private sealed class UnixProcessMicBackend : IMicrophoneBackend
    {
        private readonly Action<ReadOnlySpan<short>> _onChunk;
        private Process? _process;
        private CancellationTokenSource? _readCts;
        private Task? _readTask;

        public UnixProcessMicBackend(Action<ReadOnlySpan<short>> onChunk)
        {
            _onChunk = onChunk;
        }

        public Task StartAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var (tool, args) = ResolveRecorderCommand();
            if (tool is null)
            {
                throw new InvalidOperationException("no audio recorder found (install parecord or arecord)");
            }

            var psi = new ProcessStartInfo
            {
                FileName = tool,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };

            var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                throw new InvalidOperationException($"could not start {tool}");
            }

            _process = process;
            _readCts = new CancellationTokenSource();
            _readTask = Task.Run(() => ReadLoopAsync(process, _readCts.Token));
            return Task.CompletedTask;
        }

        private async Task ReadLoopAsync(Process process, CancellationToken ct)
        {
            var stream = process.StandardOutput.BaseStream;
            var buffer = new byte[1601];
            var scratch = new short[buffer.Length / 2];
            var hasCarry = false;
            byte carryByte = 0;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var offset = hasCarry ? 1 : 0;
                    if (hasCarry)
                    {
                        buffer[0] = carryByte;
                        hasCarry = false;
                    }

                    var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    var total = offset + read;
                    if ((total & 1) != 0)
                    {
                        carryByte = buffer[total - 1];
                        hasCarry = true;
                        total--;
                    }

                    var sampleCount = total / 2;
                    if (sampleCount > 0)
                    {
                        Buffer.BlockCopy(buffer, 0, scratch, 0, sampleCount * 2);
                        _onChunk(scratch.AsSpan(0, sampleCount));
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }

        public async Task StopAsync(CancellationToken ct)
        {
            var process = _process;
            var cts = _readCts;
            var readTask = _readTask;
            _process = null;
            _readCts = null;
            _readTask = null;

            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                }
            }

            if (process is not null)
            {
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
            }

            if (readTask is not null)
            {
                try
                {
                    await readTask.WaitAsync(TimeSpan.FromSeconds(1.5), ct).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            process?.Dispose();
            cts?.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }

        private static (string? Tool, string Args) ResolveRecorderCommand()
        {
            if (CommandExists("parecord"))
            {
                return ("parecord", "--format=s16le --rate=16000 --channels=1 --raw");
            }

            if (CommandExists("arecord"))
            {
                return ("arecord", "-f S16_LE -r 16000 -c 1 -t raw -q");
            }

            return (null, string.Empty);
        }

        private static bool CommandExists(string name)
        {
            var pathVar = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathVar))
            {
                return false;
            }

            foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate))
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }

            return false;
        }
    }
}
