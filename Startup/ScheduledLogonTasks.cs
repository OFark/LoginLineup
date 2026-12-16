using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace LoginLineup;

internal enum LogonTaskState { Checked, Disabled, Error, Unverified }
internal enum ScheduledTaskRuntimeState { Unknown = 0, Disabled = 1, Queued = 2, Ready = 3, Running = 4 }

internal sealed record LogonTask(string Path, string Account, bool Enabled, LogonTaskState State, string Details)
{
    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];
    public bool HasEnabledLogonTrigger { get; init; }
    public bool CanShowInMainWindow { get; init; }
    public string? AccountSid { get; init; }
    public uint? LastResult { get; init; }
    public DateTime? LastRunAt { get; init; }
    public ScheduledTaskRuntimeState RuntimeState { get; init; }

    public string RunningStatus => RuntimeState switch
    {
        ScheduledTaskRuntimeState.Running => "Running",
        ScheduledTaskRuntimeState.Queued => "Queued",
        ScheduledTaskRuntimeState.Ready or ScheduledTaskRuntimeState.Disabled => "Not running",
        _ => "Unknown"
    };

    public string Status => State switch
    {
        LogonTaskState.Checked => "No issues found",
        LogonTaskState.Disabled => "Disabled",
        LogonTaskState.Error => "Error",
        _ => "Couldn’t verify"
    };

    public static LogonTask Unavailable(string path) =>
        new(path, "—", false, LogonTaskState.Unverified, "This selected task was removed, is no longer a logon task, or couldn’t be read.");
}

internal sealed record LogonTaskInventory(IReadOnlyList<LogonTask> Tasks, bool IsComplete)
{
    public IEnumerable<LogonTask> WithSelectedPaths(IEnumerable<string> selectedPaths) =>
        Tasks.Concat(selectedPaths.Except(Tasks.Select(task => task.Path), StringComparer.OrdinalIgnoreCase)
                .Select(LogonTask.Unavailable))
            .OrderBy(task => task.Path, StringComparer.CurrentCultureIgnoreCase);
}

internal static class ScheduledLogonTasks
{
    private static readonly XNamespace taskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static bool IsReadError(Exception error) =>
        error is COMException or TypeLoadException or UnauthorizedAccessException or System.Security.SecurityException;

    public static Task<LogonTaskInventory> ReadAsync() => Task.Run(() =>
    {
        dynamic service = Connect();
        var tasks = new List<LogonTask>();
        bool complete = true;
        ReadFolder(service.GetFolder("\\"), tasks, ref complete);
        var accounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resolvedTasks = tasks.Select(task => ResolveAccount(task, accounts))
            .OrderBy(task => task.Path, StringComparer.CurrentCultureIgnoreCase).ToArray();
        return new LogonTaskInventory(resolvedTasks, complete);
    });

    public static Task<LogonTask> SetEnabledAsync(string path, bool enabled) => Task.Run(() =>
    {
        dynamic service = Connect();
        int separator = path.LastIndexOf('\\');
        string folderPath = separator == 0 ? "\\" : path[..separator];
        dynamic folder = service.GetFolder(folderPath);
        return SetRegisteredTaskEnabled(path, (object)folder.GetTask(path[(separator + 1)..]), enabled);
    });

    private static LogonTask SetRegisteredTaskEnabled(string path, object registeredTask, bool enabled)
    {
        dynamic registered = registeredTask;
        bool taskEnabled = registered.Enabled;
        var task = ReadDefinition(path, taskEnabled, (string)registered.Xml) ??
            throw new InvalidOperationException("This task no longer has a logon trigger.");
        if (enabled && !task.HasEnabledLogonTrigger)
        {
            throw new InvalidOperationException("All logon triggers for this task are disabled. Enable a logon trigger in Task Scheduler first.");
        }

        if (taskEnabled != enabled)
        {
            registered.Enabled = enabled;
            task = ReadDefinition(path, (bool)registered.Enabled, (string)registered.Xml) ??
                throw new InvalidOperationException("This task no longer has a logon trigger.");
        }

        LogonTask updated = ReadRuntimeInfo(task, registered);
        return ResolveAccount(updated, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private static object Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    private static LogonTask ResolveAccount(LogonTask task, Dictionary<string, string> accounts)
    {
        string sid = task.Account;
        if (!sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
        {
            return task;
        }

        if (!accounts.TryGetValue(sid, out string? account))
        {
            try
            {
                account = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
            }
            catch (Exception error) when (error is ArgumentException or IdentityNotMappedException or UnauthorizedAccessException
                or System.Security.SecurityException || error.GetType() == typeof(SystemException))
            {
                account = sid;
            }

            accounts.Add(sid, account);
        }

        return task with { Account = account, AccountSid = sid };
    }

    private static void ReadFolder(dynamic folder, List<LogonTask> tasks, ref bool complete)
    {
        const int includeHiddenTasks = 1;
        try
        {
            foreach (dynamic registered in folder.GetTasks(includeHiddenTasks))
            {
                try
                {
                    if (ReadDefinition((string)registered.Path, (bool)registered.Enabled, (string)registered.Xml) is { } task)
                    {
                        tasks.Add(ReadRuntimeInfo(task, registered));
                    }
                }
                catch (Exception error) when (error is COMException or UnauthorizedAccessException or XmlException)
                {
                    complete = false;
                }
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            complete = false;
        }

        try
        {
            foreach (dynamic child in folder.GetFolders(0))
            {
                ReadFolder(child, tasks, ref complete);
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            complete = false;
        }
    }

    private static LogonTask ReadRuntimeInfo(LogonTask task, dynamic registered)
    {
        try
        {
            task = task with { RuntimeState = (ScheduledTaskRuntimeState)(int)registered.State };
            task = task with { LastResult = unchecked((uint)(int)registered.LastTaskResult) };
            DateTime lastRun = registered.LastRunTime;
            // Task Scheduler uses 30 November 1999 as a placeholder for tasks with no run time.
            return lastRun > new DateTime(1999, 11, 30) ? task with { LastRunAt = lastRun } : task;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            return task;
        }
    }

    internal static LogonTask? ReadDefinition(string path, bool taskEnabled, string xml)
    {
        XElement definition = XElement.Parse(xml);
        var logonTriggers = definition.Element(taskNamespace + "Triggers")?
            .Elements(taskNamespace + "LogonTrigger").ToArray();
        if (logonTriggers is not { Length: > 0 })
        {
            return null;
        }

        var principal = definition.Element(taskNamespace + "Principals")?.Element(taskNamespace + "Principal");
        string account = (string?)principal?.Element(taskNamespace + "UserId") ??
            (string?)principal?.Element(taskNamespace + "GroupId") ?? "—";
        bool hasEnabledLogonTrigger = logonTriggers.Any(trigger => (bool?)trigger.Element(taskNamespace + "Enabled") != false);
        bool enabled = taskEnabled && hasEnabledLogonTrigger;
        var issues = new List<(LogonTaskState State, string Reason)>();
        var actions = definition.Element(taskNamespace + "Actions")?.Elements().ToArray() ?? [];
        foreach (var action in actions)
        {
            if (action.Name != taskNamespace + "Exec")
            {
                issues.Add((LogonTaskState.Unverified, "This action has no executable path to check."));
                continue;
            }

            string? command = (string?)action.Element(taskNamespace + "Command");
            if (string.IsNullOrWhiteSpace(command))
            {
                issues.Add((LogonTaskState.Error, "The action has no executable configured."));
            }
            else if (CheckPath(command, isDirectory: false) is { } commandIssue)
            {
                issues.Add(commandIssue);
            }

            if ((string?)action.Element(taskNamespace + "WorkingDirectory") is { Length: > 0 } directory &&
                CheckPath(directory, isDirectory: true) is { } directoryIssue)
            {
                issues.Add(directoryIssue);
            }
        }

        if (actions.Length == 0)
        {
            issues.Add((LogonTaskState.Error, "The task has no action configured."));
        }

        var settings = definition.Element(taskNamespace + "Settings");
        if ((bool?)settings?.Element(taskNamespace + "AllowStartOnDemand") == false)
        {
            issues.Add((LogonTaskState.Error, "Task Scheduler has disabled on-demand starts for this task."));
        }

        bool canShow = hasEnabledLogonTrigger && issues.Count == 0;
        if (!taskEnabled)
        {
            issues.Add((LogonTaskState.Disabled, "The task is disabled."));
        }

        if (!hasEnabledLogonTrigger)
        {
            issues.Add((LogonTaskState.Disabled, "All logon triggers are disabled."));
        }

        LogonTaskState state = issues.Any(issue => issue.State == LogonTaskState.Error) ? LogonTaskState.Error
            : !enabled ? LogonTaskState.Disabled : issues.Count > 0 ? LogonTaskState.Unverified : LogonTaskState.Checked;
        string details = string.Join(Environment.NewLine, issues.Select(issue => issue.Reason).Distinct());
        return new LogonTask(path, account, enabled, state, details)
        {
            HasEnabledLogonTrigger = hasEnabledLogonTrigger,
            CanShowInMainWindow = canShow
        };
    }

    private static (LogonTaskState, string)? CheckPath(string configuredPath, bool isDirectory)
    {
        string path = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
        string label = isDirectory ? "Working directory" : "Executable";
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.Contains('%') || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
            {
                return (LogonTaskState.Unverified, $"{label} could not be checked locally: {configuredPath}");
            }

            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Directory) != isDirectory)
            {
                return (LogonTaskState.Error, $"{label} points to the wrong type of file or folder: {path}");
            }

            return null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            return (LogonTaskState.Error, $"{label} is missing: {path}");
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (LogonTaskState.Error, $"{label} has an invalid path: {path}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (LogonTaskState.Unverified, $"{label} could not be accessed: {path}");
        }
    }
}
