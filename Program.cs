using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class Program
{
    private const string Version = "0.2.2";

    private const string DefaultRuntimeDirectory =
        @"C:\TurboQuant_Test\runtime";

    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TurboQuantLauncher",
        "logs");

    private const uint CREATE_SUSPENDED = 0x00000004;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE =
        0x00002000;

    private const int JobObjectExtendedLimitInformation = 9;

    private const uint STARTF_USESTDHANDLES = 0x00000100;

    private const uint INFINITE = 0xFFFFFFFF;
    private const uint WAIT_OBJECT_0 = 0;
    private const uint WAIT_TIMEOUT = 258;

    private const int STD_INPUT_HANDLE = -10;
    private const int STD_OUTPUT_HANDLE = -11;
    private const int STD_ERROR_HANDLE = -12;

    private static readonly object LogLock = new();
    private static readonly object HandleLock = new();

    private static IntPtr JobHandle = IntPtr.Zero;
    private static IntPtr ChildHandle = IntPtr.Zero;

    private static int Stopping;

    private static int Main(string[] args)
    {
        IntPtr environmentBlock = IntPtr.Zero;
        PROCESS_INFORMATION processInfo = default;

        bool childCreated = false;
        bool childAssigned = false;

        try
        {
            if (args.Length == 1 &&
                args[0] == "--launcher-version")
            {
                Console.WriteLine(
                    $"TurboQuantLauncher {Version}");

                return 0;
            }

            Directory.CreateDirectory(LogDirectory);
            Log($"Launcher version: {Version}");

            string? configuredRuntime = Environment.GetEnvironmentVariable(
                "TURBOQUANT_RUNTIME_DIR");
            RuntimeSelection selection = SelectRuntime(args, configuredRuntime);
            string runtimeDirectory = selection.Directory;
            string? configuredCuda = Environment.GetEnvironmentVariable(
                "TURBOQUANT_CUDA_DIR");
            string? cudaDirectory = string.IsNullOrWhiteSpace(configuredCuda)
                ? selection.VendorDirectory
                : Path.GetFullPath(configuredCuda);

            string executable = Path.Combine(
                runtimeDirectory,
                "llama-server.exe");

            if (!File.Exists(executable))
            {
                throw new FileNotFoundException(
                    "TurboQuant server not found.");
            }

            if (cudaDirectory is not null && !Directory.Exists(cudaDirectory))
            {
                throw new DirectoryNotFoundException(
                    "TURBOQUANT_CUDA_DIR does not exist.");
            }

            List<string> translatedArgs = selection.UseStockArguments
                ? selection.Arguments
                : TranslateArguments(selection.Arguments.ToArray());
            Log($"Runtime: {selection.Name}");

            string commandLine =
                BuildCommandLine(executable, translatedArgs);

            environmentBlock =
                BuildEnvironmentBlock(runtimeDirectory, cudaDirectory);

            JobHandle = CreateJobObjectW(
                IntPtr.Zero,
                null);

            if (JobHandle == IntPtr.Zero)
            {
                throw LastWin32Error(
                    "CreateJobObjectW");
            }

            ConfigureJobObject(JobHandle);

            Log("Job Object created.");
            Log("KILL_ON_JOB_CLOSE enabled.");

            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                StopChild();
            };

            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                CloseJob();
            };

            var startupInfo = new STARTUPINFO
            {
                cb = (uint)Marshal.SizeOf<STARTUPINFO>(),

                dwFlags = STARTF_USESTDHANDLES,

                hStdInput =
                    GetStdHandle(STD_INPUT_HANDLE),

                hStdOutput =
                    GetStdHandle(STD_OUTPUT_HANDLE),

                hStdError =
                    GetStdHandle(STD_ERROR_HANDLE)
            };

            Log($"Executable: {executable}");
            Log($"Argument count: {translatedArgs.Count}");

            bool created = CreateProcessW(
                executable,
                new StringBuilder(commandLine),
                IntPtr.Zero,
                IntPtr.Zero,
                true,
                CREATE_SUSPENDED |
                CREATE_UNICODE_ENVIRONMENT,
                environmentBlock,
                runtimeDirectory,
                ref startupInfo,
                out processInfo);

            if (!created)
            {
                throw LastWin32Error(
                    "CreateProcessW");
            }

            childCreated = true;

            Log(
                $"Child PID: {processInfo.dwProcessId}");

            Log("Child created in suspended state.");

            lock (HandleLock)
            {
                ChildHandle = processInfo.hProcess;

                if (JobHandle == IntPtr.Zero ||
                    Volatile.Read(ref Stopping) != 0)
                {
                    throw new InvalidOperationException(
                        "Launcher is stopping.");
                }

                if (!AssignProcessToJobObject(
                    JobHandle,
                    processInfo.hProcess))
                {
                    throw LastWin32Error(
                        "AssignProcessToJobObject");
                }

                childAssigned = true;

                Log("Child assigned to Job Object.");

                uint resumeResult =
                    ResumeThread(processInfo.hThread);

                if (resumeResult == uint.MaxValue)
                {
                    throw LastWin32Error(
                        "ResumeThread");
                }

                Log("Child execution resumed.");
            }

            CloseHandle(processInfo.hThread);
            processInfo.hThread = IntPtr.Zero;

            uint waitResult = WaitForSingleObject(
                processInfo.hProcess,
                INFINITE);

            if (waitResult != WAIT_OBJECT_0)
            {
                throw LastWin32Error(
                    "WaitForSingleObject");
            }

            if (!GetExitCodeProcess(
                processInfo.hProcess,
                out uint exitCode))
            {
                throw LastWin32Error(
                    "GetExitCodeProcess");
            }

            Log($"Child exit code: {exitCode}");

            return unchecked((int)exitCode);
        }
        catch (Exception ex)
        {
            if (ex is Win32Exception win32)
            {
                Log(
                    $"ERROR: Win32 code " +
                    $"{win32.NativeErrorCode}");

                Console.Error.WriteLine(
                    $"TurboQuantLauncher Win32 error: " +
                    $"{win32.NativeErrorCode}");
            }
            else if (ex is UnsupportedCacheException)
            {
                Log(ex.Message);
                Console.Error.WriteLine(ex.Message);
            }
            else
            {
                Log($"ERROR: {ex.GetType().Name}");

                Console.Error.WriteLine(
                    $"TurboQuantLauncher error: " +
                    $"{ex.GetType().Name}");
            }

            return 1;
        }
        finally
        {
            if (childCreated &&
                !childAssigned &&
                processInfo.hProcess != IntPtr.Zero)
            {
                TerminateProcess(
                    processInfo.hProcess,
                    1);

                WaitForSingleObject(
                    processInfo.hProcess,
                    5000);

                Log("Unassigned child terminated.");
            }

            CloseJob();

            lock (HandleLock)
            {
                ChildHandle = IntPtr.Zero;

                if (processInfo.hThread != IntPtr.Zero)
                {
                    CloseHandle(
                        processInfo.hThread);
                }

                if (processInfo.hProcess != IntPtr.Zero)
                {
                    CloseHandle(
                        processInfo.hProcess);
                }
            }

            if (environmentBlock != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(
                    environmentBlock);
            }

            Log("Launcher cleanup completed.");
        }
    }

    private static void ConfigureJobObject(
        IntPtr job)
    {
        var limits =
            new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();

        limits.BasicLimitInformation.LimitFlags =
            JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

        if (!SetInformationJobObject(
            job,
            JobObjectExtendedLimitInformation,
            ref limits,
            (uint)Marshal.SizeOf<
                JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            throw LastWin32Error(
                "SetInformationJobObject");
        }
    }

    private static void StopChild()
    {
        if (Interlocked.Exchange(
            ref Stopping, 1) != 0)
        {
            return;
        }

        Log("Shutdown requested.");

        lock (HandleLock)
        {
            if (ChildHandle != IntPtr.Zero)
            {
                uint result = WaitForSingleObject(
                    ChildHandle,
                    5000);

                if (result == WAIT_OBJECT_0)
                {
                    Log("Child stopped gracefully.");
                }
                else if (result == WAIT_TIMEOUT)
                {
                    Log(
                        "Graceful shutdown timeout.");
                }
            }
        }

        CloseJob();
    }

    private static void CloseJob()
    {
        lock (HandleLock)
        {
            if (JobHandle == IntPtr.Zero)
            {
                return;
            }

            IntPtr handle = JobHandle;

            JobHandle = IntPtr.Zero;

            if (CloseHandle(handle))
            {
                Log("Job Object closed.");
            }
            else
            {
                Log(
                    "Job close error: " +
                    Marshal.GetLastWin32Error());
            }
        }
    }

    private sealed record RuntimeSelection(
        string Name, string Directory, string? VendorDirectory,
        bool UseStockArguments, List<string> Arguments);

    private sealed class UnsupportedCacheException(string message) : Exception(message);

    private static RuntimeSelection SelectRuntime(string[] args, string? configuredRuntime)
    {
        var forwarded = new List<string>(args);
        if (!string.IsNullOrWhiteSpace(configuredRuntime))
        {
            return new("explicit", Path.GetFullPath(configuredRuntime), null, false, forwarded);
        }

        string? model = null;
        bool vision = false;
        bool textOnly = false;
        bool allowFallback = false;
        var turboOptions = new List<(int Index, string Option, bool Inline)>();
        for (int i = 0; i < forwarded.Count; i++)
        {
            string arg = forwarded[i];
            string option = arg.Split('=', 2)[0];
            switch (option)
            {
                case "--turboquant-allow-q8-fallback" when arg == option:
                    allowFallback = true;
                    forwarded.RemoveAt(i--);
                    break;
                case "-m":
                case "--model":
                    model = ReadOptionValue(forwarded, ref i, option);
                    break;
                case "--mmproj":
                case "--mmproj-url":
                case "-mm":
                case "-mmu":
                    _ = ReadOptionValue(forwarded, ref i, option);
                    vision = true;
                    break;
                case "--no-mmproj":
                case "--no-mmproj-auto":
                    textOnly = true;
                    break;
                case "-ctk":
                case "-ctv":
                case "--cache-type-k":
                case "--cache-type-v":
                case "-ctkd":
                case "-ctvd":
                case "--cache-type-k-draft":
                case "--cache-type-v-draft":
                    string value = ReadOptionValue(forwarded, ref i, option);
                    if (value is "turbo2" or "turbo3" or "turbo4")
                    {
                        turboOptions.Add((i, option, arg != option));
                    }
                    break;
            }
        }

        if (model is null)
        {
            return new("legacy", DefaultRuntimeDirectory, null, false, forwarded);
        }

        vision &= !textOnly;
        string? architecture = GgufArchitecture.Read(model);
        if (!vision && architecture is "qwen35" or "qwen35moe")
        {
            return new(architecture, DefaultRuntimeDirectory, null, false, forwarded);
        }

        bool gemmaTurbo4Pair = turboOptions.Count == 2 &&
            turboOptions.Exists(entry => entry.Option is "-ctk" or "--cache-type-k") &&
            turboOptions.Exists(entry => entry.Option is "-ctv" or "--cache-type-v") &&
            turboOptions.TrueForAll(entry => forwarded[entry.Index] == (entry.Inline ? entry.Option + "=turbo4" : "turbo4"));
        if (!vision && architecture == "gemma4" && (turboOptions.Count == 0 || gemmaTurbo4Pair))
        {
            return new("gemma4 text", Path.Combine(Path.GetDirectoryName(DefaultRuntimeDirectory)!, "runtime-gemma4"), null, false, forwarded);
        }

        if (turboOptions.Count > 0 && !allowFallback)
        {
            throw new UnsupportedCacheException(
                $"TurboQuant cache is unverified for {architecture ?? "unknown architecture"}" +
                (vision ? " with a vision projector. " : ". ") +
                "Select a standard cache type or add --turboquant-allow-q8-fallback.");
        }

        for (int i = turboOptions.Count - 1; i >= 0; i--)
        {
            var (index, option, inline) = turboOptions[i];
            Log($"Explicit cache fallback: {forwarded[index]} -> q8_0");
            forwarded[index] = "q8_0";
            if (inline)
                forwarded.Insert(index, option);
        }

        string profile = Environment.GetEnvironmentVariable("USERPROFILE") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string backends = Path.Combine(profile, ".lmstudio", "extensions", "backends");
        return new("stock CUDA 13", Path.Combine(backends, "llama.cpp-win-x86_64-nvidia-cuda13-avx2-2.83.0"),
            Path.Combine(backends, "vendor", "win-llama-cuda13-vendor-v1"), true, forwarded);
    }

    private static List<string> TranslateArguments(
        string[] args)
    {
        var result = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];

            if (arg == "--lazy-mode" ||
                arg.StartsWith(
                    "--lazy-mode=",
                    StringComparison.Ordinal))
            {
                string mode = ReadOptionValue(
                    args,
                    ref i,
                    "--lazy-mode");

                if (mode != "auto")
                {
                    throw new NotSupportedException(
                        "Unsupported lazy-mode value.");
                }

                Log("Removed --lazy-mode auto");

                continue;
            }

            if (arg == "--load-mode" ||
                arg.StartsWith(
                    "--load-mode=",
                    StringComparison.Ordinal))
            {
                string mode = ReadOptionValue(
                    args,
                    ref i,
                    "--load-mode");

                switch (mode)
                {
                    case "mmap+mlock":

                        result.Add("--mmap");
                        result.Add("--mlock");

                        Log("Translated mmap+mlock");

                        break;

                    case "mmap":

                        result.Add("--mmap");

                        Log("Translated mmap");

                        break;

                    default:

                        throw new NotSupportedException(
                            "Unsupported load-mode value.");
                }

                continue;
            }

            result.Add(arg);
        }

        return result;
    }

    private static string ReadOptionValue(
        IReadOnlyList<string> args,
        ref int index,
        string option)
    {
        string current = args[index];
        string prefix = option + "=";

        if (current.StartsWith(
            prefix,
            StringComparison.Ordinal))
        {
            string value =
                current.Substring(prefix.Length);

            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException(
                    "Missing option value.");
            }

            return value;
        }

        if (index + 1 >= args.Count ||
            args[index + 1].StartsWith("--"))
        {
            throw new ArgumentException(
                "Missing option value.");
        }

        index++;

        return args[index];
    }

    private static string BuildCommandLine(
        string executable,
        List<string> args)
    {
        var builder = new StringBuilder();

        builder.Append(
            QuoteWindowsArgument(executable));

        foreach (string arg in args)
        {
            builder.Append(' ');

            builder.Append(
                QuoteWindowsArgument(arg));
        }

        return builder.ToString();
    }

    private static string QuoteWindowsArgument(
        string value)
    {
        var builder = new StringBuilder();

        builder.Append('"');

        int backslashes = 0;

        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                builder.Append(
                    '\\',
                    backslashes * 2 + 1);

                builder.Append('"');
            }
            else
            {
                builder.Append(
                    '\\',
                    backslashes);

                builder.Append(c);
            }

            backslashes = 0;
        }

        builder.Append(
            '\\',
            backslashes * 2);

        builder.Append('"');

        return builder.ToString();
    }

    private static IntPtr BuildEnvironmentBlock(
        string runtimeDirectory,
        string? cudaDirectory)
    {
        var variables =
            new SortedDictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (System.Collections.DictionaryEntry entry
            in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key &&
                entry.Value is string value)
            {
                variables[key] = value;
            }
        }

        variables.TryGetValue(
            "PATH",
            out string? inheritedPath);

        variables["PATH"] =
            runtimeDirectory + ";" +
            (cudaDirectory is null ? string.Empty : cudaDirectory + ";") +
            (inheritedPath ?? string.Empty);

        var builder = new StringBuilder();

        foreach (var pair in variables)
        {
            builder.Append(pair.Key);
            builder.Append('=');
            builder.Append(pair.Value);
            builder.Append('\0');
        }

        builder.Append('\0');

        return Marshal.StringToHGlobalUni(
            builder.ToString());
    }

    private static Win32Exception LastWin32Error(
        string operation)
    {
        int error = Marshal.GetLastWin32Error();

        Log($"{operation} failed: {error}");

        return new Win32Exception(error);
    }

    private static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                string path = Path.Combine(
                    LogDirectory,
                    "TurboQuantLauncher.log");

                string line =
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] " +
                    message + Environment.NewLine;

                File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Logging must not interrupt inference.
        }
    }

    [StructLayout(LayoutKind.Sequential,
        CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public uint cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION
            BasicLimitInformation;

        public IO_COUNTERS IoInfo;

        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(
        IntPtr lpJobAttributes,
        string? lpName);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int JobObjectInformationClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(
        IntPtr hJob,
        IntPtr hProcess);

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)]
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    private static extern uint ResumeThread(
        IntPtr hThread);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    private static extern uint WaitForSingleObject(
        IntPtr hHandle,
        uint dwMilliseconds);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(
        IntPtr hProcess,
        out uint lpExitCode);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(
        IntPtr hProcess,
        uint uExitCode);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(
        IntPtr hObject);

    [DllImport(
        "kernel32.dll",
        SetLastError = true)]
    private static extern IntPtr GetStdHandle(
        int nStdHandle);
}
