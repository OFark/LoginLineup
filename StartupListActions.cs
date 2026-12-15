using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LoginLineup;

internal static partial class StartupListActions
{
    internal sealed record Target(string Name, StartupApp? App);
    internal sealed record Result(int CloseRequests, IReadOnlyList<string> Issues)
    {
        public IReadOnlyList<BackgroundProcess> BackgroundProcesses { get; init; } = [];
    }

    internal sealed record BackgroundProcess(string Name, int Id, long StartedAt);
    private sealed record RunningApp(Process Process, string? FilePath, string? AppId, long? StartedAt);
    private const uint QueryLimitedInformation = 0x1000;

    public static Task<T> RunOnStaAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }

    public static Result RunAll(Action<StartupApp> runApp, IEnumerable<Target> targets, bool waitForCalm,
        CalmSettings settings, IReadOnlyDictionary<string, BenchmarkResult> benchmarks)
    {
        var issues = new List<string>();
        var pacing = new StartupPacing(settings, benchmarks);
        foreach (var target in targets)
        {
            if (target.App is not { } app)
            {
                issues.Add($"{target.Name} — startup registration unavailable.");
                continue;
            }

            try
            {
                pacing.BeforeLaunchAsync(app, waitForCalm).GetAwaiter().GetResult();
                long launchTimestamp = Stopwatch.GetTimestamp();
                runApp(app);
                pacing.Launched(app, waitForCalm, launchTimestamp);
            }
            catch (Exception error) when (StartupListStore.IsStartupError(error))
            {
                issues.Add($"{target.Name} — {error.Message}");
            }
        }

        return new Result(0, issues);
    }

    public static IReadOnlyDictionary<string, bool?> ReadRunningStatus(IReadOnlyList<StartupApp> apps)
    {
        var statuses = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        var processes = Process.GetProcesses();
        try
        {
            var running = ReadRunningApps(processes, apps.Any(app => app is PackagedStartupApp), readStartTimes: false);
            var unreadableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in running.Where(process => process.FilePath is null))
            {
                try
                {
                    unreadableNames.Add(candidate.Process.ProcessName);
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    // The process may already have exited.
                }
            }

            foreach (var app in apps)
            {
                var (filePath, appId) = GetProcessIdentity(app);
                statuses[StartupListItem.FromApp(app).Key] = filePath is null && appId is null
                    ? null
                    : running.Any(process => Matches(process, filePath, appId))
                        ? true
                        : filePath is not null && unreadableNames.Contains(Path.GetFileNameWithoutExtension(filePath))
                            ? null
                            : false;
            }
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        return statuses;
    }

    public static Result StopAll(IEnumerable<Target> targets)
    {
        var issues = new List<string>();
        int closeRequests = 0;
        var background = new Dictionary<int, BackgroundProcess>();
        var apps = targets.ToArray();
        bool inspectPackageIds = apps.Any(target => target.App is PackagedStartupApp);
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? user = identity.User;
        var processes = Process.GetProcesses();
        try
        {
            var running = ReadRunningApps(processes, inspectPackageIds, readStartTimes: true);

            var notified = new HashSet<int>();
            var matched = new List<(string Name, RunningApp[] Processes)>();
            foreach (var target in apps)
            {
                var (filePath, appId) = GetProcessIdentity(target.App);
                if (filePath is null && appId is null)
                {
                    issues.Add($"{target.Name} — no distinct app process could be identified.");
                    continue;
                }

                var candidates = running.Where(process => Matches(process, filePath, appId)).ToArray();
                matched.Add((target.Name, candidates));
                foreach (var candidate in candidates)
                {
                    try
                    {
                        if (!notified.Contains(candidate.Process.Id) &&
                            !candidate.Process.HasExited && candidate.Process.CloseMainWindow())
                        {
                            notified.Add(candidate.Process.Id);
                            closeRequests++;
                        }
                    }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                    {
                        // The app may have exited or may deny a close request.
                    }
                }
            }

            if (closeRequests > 0)
            {
                // Let tray apps hide their windows, and let apps display any save prompts.
                Thread.Sleep(500);
            }

            foreach (var (name, candidates) in matched)
            {
                var remaining = new List<RunningApp>();
                bool hasWindow = false;
                foreach (var candidate in candidates)
                {
                    try
                    {
                        candidate.Process.Refresh();
                        if (!candidate.Process.HasExited)
                        {
                            remaining.Add(candidate);
                            hasWindow |= candidate.Process.MainWindowHandle != IntPtr.Zero;
                        }
                    }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                    {
                        // An exiting or inaccessible process is not a safe termination target.
                    }
                }

                if (hasWindow)
                {
                    if (!candidates.Any(candidate => notified.Contains(candidate.Process.Id)))
                    {
                        issues.Add($"{name} — its window did not accept a close request.");
                    }

                    continue;
                }

                foreach (var candidate in remaining)
                {
                    using var handle = OpenProcess(QueryLimitedInformation, false, candidate.Process.Id);
                    if (candidate.StartedAt is long startedAt && !handle.IsInvalid &&
                        GetProcessTimes(handle, out long currentStart, out long exit, out _, out _) &&
                        currentStart == startedAt && exit == 0 && IsOwnedByUser(handle, user))
                    {
                        background.TryAdd(candidate.Process.Id, new BackgroundProcess(name, candidate.Process.Id, startedAt));
                    }
                    else
                    {
                        issues.Add($"{name} — Windows did not make this background process available to stop.");
                    }
                }
            }
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        return new Result(closeRequests, issues) { BackgroundProcesses = background.Values.ToArray() };
    }

    public static IReadOnlyList<string> EndBackgroundProcesses(IEnumerable<BackgroundProcess> processes)
    {
        const uint terminate = 0x0001;
        const int invalidParameter = 87;
        using var identity = WindowsIdentity.GetCurrent();
        var issues = new List<string>();
        foreach (var candidate in processes)
        {
            if (candidate.Id == Environment.ProcessId)
            {
                continue;
            }

            using var handle = OpenProcess(QueryLimitedInformation | terminate, false, candidate.Id);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != invalidParameter)
                {
                    issues.Add($"{candidate.Name} — {new Win32Exception(error).Message}");
                }

                continue;
            }

            // A PID may have been reused while the user was considering the prompt.
            if (!GetProcessTimes(handle, out long startedAt, out long exit, out _, out _))
            {
                issues.Add($"{candidate.Name} — Windows couldn’t verify the background process.");
                continue;
            }

            if (startedAt != candidate.StartedAt || exit != 0)
            {
                continue;
            }

            if (!IsOwnedByUser(handle, identity.User))
            {
                issues.Add($"{candidate.Name} — Windows couldn’t verify the process owner.");
                continue;
            }

            try
            {
                using var process = Process.GetProcessById(candidate.Id);
                if (process.HasExited)
                {
                    continue;
                }

                if (process.MainWindowHandle != IntPtr.Zero)
                {
                    if (!process.CloseMainWindow())
                    {
                        issues.Add($"{candidate.Name} — its window did not accept a close request.");
                    }
                }
                else if (!TerminateProcess(handle, 1))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (!process.HasExited)
                    {
                        issues.Add($"{candidate.Name} — {new Win32Exception(error).Message}");
                    }
                }
            }
            catch (Win32Exception error)
            {
                issues.Add($"{candidate.Name} — {error.Message}");
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                // The process exited before the stop could be sent.
            }
        }

        return issues;
    }

    private static bool IsOwnedByUser(SafeProcessHandle process, SecurityIdentifier? user)
    {
        const uint tokenQuery = 0x0008;
        if (user is null || !OpenProcessToken(process, tokenQuery, out var token))
        {
            return false;
        }

        using (token)
        {
            try
            {
                using var owner = new WindowsIdentity(token.DangerousGetHandle());
                return owner.User is { } ownerSid && user.Equals(ownerSid);
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or ArgumentException or Win32Exception)
            {
                return false;
            }
        }
    }

    private static bool Matches(RunningApp process, string? filePath, string? appId)
    {
        if (appId is not null && process.AppId is not null)
        {
            return appId.Equals(process.AppId, StringComparison.OrdinalIgnoreCase);
        }

        return filePath is not null && filePath.Equals(process.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    private static (string? FilePath, string? AppId) GetProcessIdentity(StartupApp? app)
    {
        string? appId = app is PackagedStartupApp { AppUserModelId: { Length: > 0 } id } ? id : null;
        if (app?.FilePath is not string path || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return (null, appId);
        }

        // A shared launcher can host unrelated tasks. Its file path is not an app identity.
        if (Path.GetFileName(path).ToLowerInvariant() is
            "cmd.exe" or "powershell.exe" or "pwsh.exe" or "rundll32.exe" or "wscript.exe" or
            "cscript.exe" or "mshta.exe" or "regsvr32.exe" or "explorer.exe" or "dotnet.exe" or
            "python.exe" or "pythonw.exe" or "java.exe" or "javaw.exe" or "node.exe" or
            "conhost.exe" or "dllhost.exe" or "svchost.exe" or "taskhostw.exe" or "msiexec.exe")
        {
            return (null, appId);
        }

        return (Path.GetFullPath(path), appId);
    }

    private static List<RunningApp> ReadRunningApps(Process[] processes, bool inspectPackageIds, bool readStartTimes)
    {
        using var currentProcess = Process.GetCurrentProcess();
        int sessionId = currentProcess.SessionId;
        var path = new StringBuilder(32768);
        var appId = inspectPackageIds ? new StringBuilder(256) : null;
        var running = new List<RunningApp>();
        foreach (Process process in processes)
        {
            if (ReadRunningApp(process, sessionId, path, appId, readStartTimes) is { } candidate)
            {
                running.Add(candidate);
            }
        }

        return running;
    }

    private static RunningApp? ReadRunningApp(
        Process process, int sessionId, StringBuilder path, StringBuilder? appIdBuffer, bool readStartTime)
    {
        try
        {
            if (process.Id == Environment.ProcessId || process.SessionId != sessionId)
            {
                return null;
            }
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return null;
        }

        using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
        if (handle.IsInvalid)
        {
            return new RunningApp(process, null, null, null);
        }

        int pathLength = path.Capacity;
        string? filePath = QueryFullProcessImageName(handle, 0, path, ref pathLength) ? path.ToString() : null;
        string? appId = null;
        if (appIdBuffer is not null)
        {
            uint length = (uint)appIdBuffer.Capacity;
            if (GetApplicationUserModelId(handle, ref length, appIdBuffer) == 0)
            {
                appId = appIdBuffer.ToString();
            }
        }

        long? startedAt = readStartTime && GetProcessTimes(handle, out long creation, out _, out _, out _) ? creation : null;
        return new RunningApp(process, filePath, appId, startedAt);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint size, StringBuilder appId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
}
