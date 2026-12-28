using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AiManager.Services;

public sealed class PtySession : IDisposable
{
    private readonly Action<byte[]> _writeImpl;
    private readonly Action<int, int> _resizeImpl;
    private readonly Action _stopImpl;
    private int _disposed;
    private int _exitedFired;
    private volatile bool _isRunning = true;

    private PtySession(
        string shellName,
        Action<byte[]> writeImpl,
        Action<int, int> resizeImpl,
        Action stopImpl)
    {
        ShellName = shellName;
        _writeImpl = writeImpl;
        _resizeImpl = resizeImpl;
        _stopImpl = stopImpl;
    }

    public string ShellName { get; }
    public bool IsRunning => _isRunning;
    public event Action<byte[]>? DataReceived;
    public event Action<int>? Exited;

    public void Write(string text)
    {
        if (string.IsNullOrEmpty(text) || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Write(Encoding.UTF8.GetBytes(text));
    }

    public void Write(byte[] data)
    {
        if (data.Length == 0 || Volatile.Read(ref _disposed) != 0 || !_isRunning)
        {
            return;
        }

        try
        {
            _writeImpl(data);
        }
        catch
        {
        }
    }

    public void Resize(int cols, int rows)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_isRunning)
        {
            return;
        }

        var c = Math.Clamp(cols, 2, 500);
        var r = Math.Clamp(rows, 2, 200);
        try
        {
            _resizeImpl(c, r);
        }
        catch
        {
        }
    }

    public void Stop()
    {
        if (!_isRunning)
        {
            return;
        }

        try
        {
            _stopImpl();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
    }

    private void RaiseData(byte[] bytes)
    {
        DataReceived?.Invoke(bytes);
    }

    private void RaiseExited(int exitCode)
    {
        _isRunning = false;
        if (Interlocked.Exchange(ref _exitedFired, 1) == 0)
        {
            Exited?.Invoke(exitCode);
        }
    }

    public static PtySession Start(
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        int cols,
        int rows)
    {
        var effectiveDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var clampedCols = Math.Clamp(cols, 2, 500);
        var clampedRows = Math.Clamp(rows, 2, 200);

        var env = BuildMergedEnvironment(environment);

        return OperatingSystem.IsWindows()
            ? StartWindows(effectiveDir, env, clampedCols, clampedRows)
            : StartPosix(effectiveDir, env, clampedCols, clampedRows);
    }

    private static Dictionary<string, string> BuildMergedEnvironment(IReadOnlyDictionary<string, string>? extra)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var merged = new Dictionary<string, string>(comparer);

        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v &&
                !string.IsNullOrWhiteSpace(k) &&
                !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            {
                merged[k] = v;
            }
        }

        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                if (!string.IsNullOrWhiteSpace(k) &&
                    !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    merged[k] = v;
                }
            }
        }

        merged["TERM"] = "xterm-256color";
        merged["COLORTERM"] = "truecolor";
        return merged;
    }

    private static PtySession StartWindows(
        string workingDirectory,
        Dictionary<string, string> env,
        int cols,
        int rows)
    {
        if (!Win32.CreatePipe(out var ptyInRead, out var hostInWrite, IntPtr.Zero, 0))
        {
            throw new InvalidOperationException($"CreatePipe failed: {Marshal.GetLastWin32Error()}");
        }

        if (!Win32.CreatePipe(out var hostOutRead, out var ptyOutWrite, IntPtr.Zero, 0))
        {
            Win32.CloseHandle(ptyInRead);
            Win32.CloseHandle(hostInWrite);
            throw new InvalidOperationException($"CreatePipe failed: {Marshal.GetLastWin32Error()}");
        }

        var hPC = IntPtr.Zero;
        var attrList = IntPtr.Zero;
        var attrListInitialized = false;
        var envPtr = IntPtr.Zero;
        var pProcess = IntPtr.Zero;
        var pThread = IntPtr.Zero;

        try
        {
            var hr = Win32.CreatePseudoConsole(new Win32.COORD((short)cols, (short)rows), ptyInRead, ptyOutWrite, 0, out hPC);
            if (hr != 0 || hPC == IntPtr.Zero)
            {
                throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{hr:X8}");
            }

            var attrSize = IntPtr.Zero;
            Win32.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
            attrList = Marshal.AllocHGlobal(attrSize);
            if (!Win32.InitializeProcThreadAttributeList(attrList, 1, 0, ref attrSize))
            {
                Marshal.FreeHGlobal(attrList);
                attrList = IntPtr.Zero;
                throw new InvalidOperationException($"InitializeProcThreadAttributeList failed: {Marshal.GetLastWin32Error()}");
            }

            attrListInitialized = true;

            if (!Win32.UpdateProcThreadAttribute(
                attrList,
                0,
                (IntPtr)Win32.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                hPC,
                (IntPtr)IntPtr.Size,
                IntPtr.Zero,
                IntPtr.Zero))
            {
                throw new InvalidOperationException($"UpdateProcThreadAttribute failed: {Marshal.GetLastWin32Error()}");
            }

            var (shellPath, shellDisplay, commandLine) = ResolveWindowsShell();

            var si = new Win32.STARTUPINFOEXW
            {
                StartupInfo = new Win32.STARTUPINFOW
                {
                    cb = Marshal.SizeOf<Win32.STARTUPINFOEXW>(),
                    dwFlags = Win32.STARTF_USESTDHANDLES
                },
                lpAttributeList = attrList
            };

            var envSb = new StringBuilder();
            foreach (var (k, v) in env.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                envSb.Append(k).Append('=').Append(v).Append('\0');
            }

            envSb.Append('\0');
            var envBytes = Encoding.Unicode.GetBytes(envSb.ToString());
            envPtr = Marshal.AllocHGlobal(envBytes.Length);
            Marshal.Copy(envBytes, 0, envPtr, envBytes.Length);

            var flags = Win32.EXTENDED_STARTUPINFO_PRESENT | Win32.CREATE_UNICODE_ENVIRONMENT;
            if (!Win32.CreateProcessW(
                shellPath,
                new StringBuilder(commandLine),
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                flags,
                envPtr,
                workingDirectory,
                ref si,
                out var pi))
            {
                throw new InvalidOperationException($"CreateProcessW failed: {Marshal.GetLastWin32Error()}");
            }

            pProcess = pi.hProcess;
            pThread = pi.hThread;
            Win32.CloseHandle(pThread);
            pThread = IntPtr.Zero;

            Win32.CloseHandle(ptyInRead);
            ptyInRead = IntPtr.Zero;
            Win32.CloseHandle(ptyOutWrite);
            ptyOutWrite = IntPtr.Zero;

            var writeStream = new FileStream(new SafeFileHandle(hostInWrite, true), FileAccess.Write, 4096, isAsync: false);
            var readStream = new FileStream(new SafeFileHandle(hostOutRead, true), FileAccess.Read, 4096, isAsync: false);
            hostInWrite = IntPtr.Zero;
            hostOutRead = IntPtr.Zero;

            var writeLock = new object();
            var consoleLock = new object();
            var procLock = new object();
            var hPcLocal = hPC;
            var pProcLocal = pProcess;
            var consoleClosed = 0;
            hPC = IntPtr.Zero;
            pProcess = IntPtr.Zero;

            Win32.DeleteProcThreadAttributeList(attrList);
            Marshal.FreeHGlobal(attrList);
            attrList = IntPtr.Zero;
            attrListInitialized = false;
            Marshal.FreeHGlobal(envPtr);
            envPtr = IntPtr.Zero;

            void CloseWinResources(bool killProcess)
            {
                if (killProcess)
                {
                    lock (procLock)
                    {
                        if (pProcLocal != IntPtr.Zero)
                        {
                            try
                            {
                                Win32.TerminateProcess(pProcLocal, 1);
                            }
                            catch
                            {
                            }
                        }
                    }
                }

                lock (consoleLock)
                {
                    if (Interlocked.Exchange(ref consoleClosed, 1) == 0 && hPcLocal != IntPtr.Zero)
                    {
                        Win32.ClosePseudoConsole(hPcLocal);
                    }
                }

                lock (writeLock)
                {
                    try
                    {
                        writeStream.Dispose();
                    }
                    catch
                    {
                    }
                }

                try
                {
                    readStream.Dispose();
                }
                catch
                {
                }
            }

            var session = new PtySession(
                shellDisplay,
                data =>
                {
                    lock (writeLock)
                    {
                        writeStream.Write(data, 0, data.Length);
                        writeStream.Flush();
                    }
                },
                (c, r) =>
                {
                    lock (consoleLock)
                    {
                        if (Volatile.Read(ref consoleClosed) == 0 && hPcLocal != IntPtr.Zero)
                        {
                            Win32.ResizePseudoConsole(hPcLocal, new Win32.COORD((short)c, (short)r));
                        }
                    }
                },
                () => CloseWinResources(killProcess: true));

            _ = Task.Run(() =>
            {
                var buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        var read = readStream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            break;
                        }

                        var copy = new byte[read];
                        Buffer.BlockCopy(buffer, 0, copy, 0, read);
                        session.RaiseData(copy);
                    }
                }
                catch
                {
                }
            });

            _ = Task.Run(() =>
            {
                uint exitCode = 0;
                try
                {
                    Win32.WaitForSingleObject(pProcLocal, Win32.INFINITE);
                    Win32.GetExitCodeProcess(pProcLocal, out exitCode);
                }
                catch
                {
                }
                finally
                {
                    lock (procLock)
                    {
                        if (pProcLocal != IntPtr.Zero)
                        {
                            Win32.CloseHandle(pProcLocal);
                            pProcLocal = IntPtr.Zero;
                        }
                    }

                    CloseWinResources(killProcess: false);
                    session.RaiseExited((int)exitCode);
                }
            });

            return session;
        }
        catch
        {
            if (pThread != IntPtr.Zero)
            {
                Win32.CloseHandle(pThread);
            }

            if (pProcess != IntPtr.Zero)
            {
                Win32.CloseHandle(pProcess);
            }

            if (hPC != IntPtr.Zero)
            {
                Win32.ClosePseudoConsole(hPC);
            }

            if (attrList != IntPtr.Zero)
            {
                if (attrListInitialized)
                {
                    Win32.DeleteProcThreadAttributeList(attrList);
                }

                Marshal.FreeHGlobal(attrList);
            }

            if (envPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(envPtr);
            }

            if (ptyInRead != IntPtr.Zero)
            {
                Win32.CloseHandle(ptyInRead);
            }

            if (hostInWrite != IntPtr.Zero)
            {
                Win32.CloseHandle(hostInWrite);
            }

            if (hostOutRead != IntPtr.Zero)
            {
                Win32.CloseHandle(hostOutRead);
            }

            if (ptyOutWrite != IntPtr.Zero)
            {
                Win32.CloseHandle(ptyOutWrite);
            }

            throw;
        }
    }

    private static (string Path, string DisplayName, string CommandLine) ResolveWindowsShell()
    {
        var pwsh = FindOnPath("pwsh.exe", true);
        if (pwsh is not null)
        {
            return (pwsh, "pwsh", $"\"{pwsh}\" -NoLogo");
        }

        var ps = FindOnPath("powershell.exe", true);
        if (ps is not null)
        {
            return (ps, "powershell", $"\"{ps}\" -NoLogo");
        }

        var cmd = FindOnPath("cmd.exe", true) ?? Path.Combine(Environment.SystemDirectory, "cmd.exe");
        return (cmd, "cmd", $"\"{cmd}\"");
    }

    private static PtySession StartPosix(
        string workingDirectory,
        Dictionary<string, string> env,
        int cols,
        int rows)
    {
        var oRdwr = 2;
        var oNoctty = OperatingSystem.IsMacOS() ? 0x20000 : 0x100;
        var tiocSwinsz = OperatingSystem.IsMacOS() ? unchecked((int)0x80087467) : 0x5414;
        var tiocSctty = OperatingSystem.IsMacOS() ? 0x20007461 : 0x540E;

        var masterFd = Posix.posix_openpt(oRdwr | oNoctty);
        if (masterFd < 0)
        {
            throw new InvalidOperationException($"posix_openpt failed: {Marshal.GetLastWin32Error()}");
        }

        if (Posix.grantpt(masterFd) != 0 || Posix.unlockpt(masterFd) != 0)
        {
            Posix.close(masterFd);
            throw new InvalidOperationException($"grantpt/unlockpt failed: {Marshal.GetLastWin32Error()}");
        }

        var ptsPtr = Posix.ptsname(masterFd);
        var slavePath = ptsPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(ptsPtr) : null;
        if (string.IsNullOrWhiteSpace(slavePath))
        {
            Posix.close(masterFd);
            throw new InvalidOperationException("ptsname returned empty");
        }

        var ws = new Posix.WinSize
        {
            ws_row = (ushort)rows,
            ws_col = (ushort)cols,
            ws_xpixel = 0,
            ws_ypixel = 0
        };
        Posix.ioctl_winsize(masterFd, tiocSwinsz, ref ws);

        var (shellPath, shellDisplay) = ResolvePosixShell();

        var allocs = new List<IntPtr>();
        IntPtr AllocString(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var ptr = Marshal.AllocHGlobal(bytes.Length + 1);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            Marshal.WriteByte(ptr, bytes.Length, 0);
            allocs.Add(ptr);
            return ptr;
        }

        IntPtr AllocPtrArray(IReadOnlyList<IntPtr> ptrs)
        {
            var size = IntPtr.Size * (ptrs.Count + 1);
            var arr = Marshal.AllocHGlobal(size);
            for (var i = 0; i < ptrs.Count; i++)
            {
                Marshal.WriteIntPtr(arr, i * IntPtr.Size, ptrs[i]);
            }

            Marshal.WriteIntPtr(arr, ptrs.Count * IntPtr.Size, IntPtr.Zero);
            allocs.Add(arr);
            return arr;
        }

        try
        {
            var slavePathPtr = AllocString(slavePath);
            var cwdPtr = AllocString(workingDirectory);
            var shellPtr = AllocString(shellPath);
            var arg0Ptr = AllocString(shellPath);
            var arg1Ptr = AllocString("-i");
            var argvPtr = AllocPtrArray([arg0Ptr, arg1Ptr]);

            var envItemPtrs = new List<IntPtr>(env.Count);
            foreach (var (k, v) in env)
            {
                envItemPtrs.Add(AllocString($"{k}={v}"));
            }

            var envpPtr = AllocPtrArray(envItemPtrs);

            var pid = Posix.fork();
            if (pid < 0)
            {
                Posix.close(masterFd);
                throw new InvalidOperationException($"fork failed: {Marshal.GetLastWin32Error()}");
            }

            if (pid == 0)
            {
                Posix.setsid();
                var slaveFd = Posix.open(slavePathPtr, oRdwr, 0);
                if (slaveFd < 0)
                {
                    Posix._exit(126);
                }

                Posix.ioctl_int(slaveFd, tiocSctty, 0);
                Posix.dup2(slaveFd, 0);
                Posix.dup2(slaveFd, 1);
                Posix.dup2(slaveFd, 2);
                if (slaveFd > 2)
                {
                    Posix.close(slaveFd);
                }

                Posix.close(masterFd);
                Posix.chdir(cwdPtr);
                Posix.execve(shellPtr, argvPtr, envpPtr);
                Posix._exit(127);
            }

            foreach (var ptr in allocs)
            {
                Marshal.FreeHGlobal(ptr);
            }

            allocs.Clear();

            var masterHandle = new SafeFileHandle(new IntPtr(masterFd), ownsHandle: true);
            var masterStream = new FileStream(masterHandle, FileAccess.ReadWrite, 4096, isAsync: false);
            var writeLock = new object();
            var procLock = new object();
            var processReaped = false;
            var stopFlag = 0;

            void StopPosixResources()
            {
                if (Interlocked.Exchange(ref stopFlag, 1) == 0)
                {
                    lock (procLock)
                    {
                        if (!processReaped)
                        {
                            try
                            {
                                Posix.kill(-pid, 9);
                            }
                            catch
                            {
                            }
                        }
                    }
                }

                lock (writeLock)
                {
                    try
                    {
                        masterStream.Dispose();
                    }
                    catch
                    {
                    }
                }
            }

            var session = new PtySession(
                shellDisplay,
                data =>
                {
                    lock (writeLock)
                    {
                        masterStream.Write(data, 0, data.Length);
                        masterStream.Flush();
                    }
                },
                (c, r) =>
                {
                    if (Volatile.Read(ref stopFlag) != 0)
                    {
                        return;
                    }

                    var nextWs = new Posix.WinSize
                    {
                        ws_row = (ushort)r,
                        ws_col = (ushort)c,
                        ws_xpixel = 0,
                        ws_ypixel = 0
                    };
                    var refAdded = false;
                    try
                    {
                        masterHandle.DangerousAddRef(ref refAdded);
                        if (!masterHandle.IsClosed)
                        {
                            Posix.ioctl_winsize(masterHandle.DangerousGetHandle().ToInt32(), tiocSwinsz, ref nextWs);
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        if (refAdded)
                        {
                            masterHandle.DangerousRelease();
                        }
                    }
                },
                StopPosixResources);

            _ = Task.Run(() =>
            {
                var buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        var read = masterStream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            break;
                        }

                        var copy = new byte[read];
                        Buffer.BlockCopy(buffer, 0, copy, 0, read);
                        session.RaiseData(copy);
                    }
                }
                catch
                {
                }
            });

            _ = Task.Run(() =>
            {
                var status = 0;
                var exitCode = 0;
                try
                {
                    while (true)
                    {
                        var waited = Posix.waitpid(pid, out status, 0);
                        if (waited == -1 && Marshal.GetLastWin32Error() == 4)
                        {
                            continue;
                        }

                        break;
                    }

                    exitCode = (status & 0x7f) == 0 ? (status >> 8) & 0xff : 128 + (status & 0x7f);
                }
                catch
                {
                }
                finally
                {
                    lock (procLock)
                    {
                        processReaped = true;
                    }

                    Interlocked.Exchange(ref stopFlag, 1);
                    lock (writeLock)
                    {
                        try
                        {
                            masterStream.Dispose();
                        }
                        catch
                        {
                        }
                    }

                    session.RaiseExited(exitCode);
                }
            });

            return session;
        }
        finally
        {
            foreach (var ptr in allocs)
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
    }

    private static (string Path, string DisplayName) ResolvePosixShell()
    {
        var envShell = Environment.GetEnvironmentVariable("SHELL");
        if (!string.IsNullOrWhiteSpace(envShell) && File.Exists(envShell.Trim()))
        {
            var trimmed = envShell.Trim();
            return (trimmed, Path.GetFileName(trimmed));
        }

        if (File.Exists("/bin/bash"))
        {
            return ("/bin/bash", "bash");
        }

        return ("/bin/sh", "sh");
    }

    private static string? FindOnPath(string name, bool win)
    {
        if (Path.IsPathRooted(name))
        {
            return File.Exists(name) ? name : null;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        var sep = win ? ';' : ':';
        foreach (var rawDir in pathEnv.Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static class Win32
    {
        public const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        public const int STARTF_USESTDHANDLES = 0x00000100;
        public const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
        public const uint INFINITE = 0xFFFFFFFF;

        [StructLayout(LayoutKind.Sequential)]
        public struct COORD
        {
            public short X;
            public short Y;

            public COORD(short x, short y)
            {
                X = x;
                Y = y;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFOW
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFOEXW
        {
            public STARTUPINFOW StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, IntPtr lpPipeAttributes, int nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern void ClosePseudoConsole(IntPtr hPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool UpdateProcThreadAttribute(
            IntPtr lpAttributeList,
            uint dwFlags,
            IntPtr Attribute,
            IntPtr lpValue,
            IntPtr cbSize,
            IntPtr lpPreviousValue,
            IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CreateProcessW(
            string? lpApplicationName,
            StringBuilder? lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string? lpCurrentDirectory,
            ref STARTUPINFOEXW lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);
    }

    private static class Posix
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct WinSize
        {
            public ushort ws_row;
            public ushort ws_col;
            public ushort ws_xpixel;
            public ushort ws_ypixel;
        }

        [DllImport("libc", SetLastError = true)]
        public static extern int posix_openpt(int flags);

        [DllImport("libc", SetLastError = true)]
        public static extern int grantpt(int fd);

        [DllImport("libc", SetLastError = true)]
        public static extern int unlockpt(int fd);

        [DllImport("libc", SetLastError = true)]
        public static extern IntPtr ptsname(int fd);

        [DllImport("libc", SetLastError = true)]
        public static extern int open(IntPtr pathname, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        public static extern int close(int fd);

        [DllImport("libc", SetLastError = true)]
        public static extern int fork();

        [DllImport("libc", SetLastError = true)]
        public static extern int setsid();

        [DllImport("libc", SetLastError = true)]
        public static extern int dup2(int oldfd, int newfd);

        [DllImport("libc", SetLastError = true)]
        public static extern int chdir(IntPtr path);

        [DllImport("libc", SetLastError = true)]
        public static extern int execve(IntPtr pathname, IntPtr argv, IntPtr envp);

        [DllImport("libc")]
        public static extern void _exit(int status);

        [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
        public static extern int ioctl_int(int fd, int request, int arg);

        [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
        public static extern int ioctl_winsize(int fd, int request, ref WinSize arg);

        [DllImport("libc", SetLastError = true)]
        public static extern int waitpid(int pid, out int status, int options);

        [DllImport("libc", SetLastError = true)]
        public static extern int kill(int pid, int sig);
    }
}
