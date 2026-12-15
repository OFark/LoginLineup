using System.Buffers.Binary;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace LoginLineup;

internal enum StartupLocation
{
    UserRun,
    MachineRun,
    MachineRun32,
    UserStartupFolder,
    CommonStartupFolder
}

[JsonDerivedType(typeof(StartupEntry), "desktop")]
[JsonDerivedType(typeof(PackagedStartupApp), "package")]
internal abstract record StartupApp(string Name, bool IsEnabled)
{
    public string? Publisher { get; init; }
    public string? FilePath { get; init; }
    public bool StartupPolicyLocked { get; init; }
}

internal sealed record StartupEntry(
    string Name,
    bool IsEnabled,
    StartupLocation Location,
    string EntryName,
    string? Command = null,
    RegistryValueKind? CommandKind = null) : StartupApp(Name, IsEnabled);

internal interface IWindowsStartupSettings
{
    bool? ReadEnabled(StartupApp app);
    void SetEnabled(StartupApp app, bool enabled);
    void ConfigureListSignIn(bool enabled);
    void EnsureListSignInRegistered();
}

internal sealed class WindowsStartupService : IWindowsStartupSettings
{
    private const string RunSubkey = @"Microsoft\Windows\CurrentVersion\Run";
    private const string RunPath = @"Software\" + RunSubkey;
    private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string ListSignInEntry = "LoginLineup.SignIn";

    public Task<IReadOnlyList<StartupApp>> ListPackagedAppsAsync() => PackagedStartupApps.ListAsync();

    public void EnsureListSignInRegistered()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var run = root.OpenSubKey(RunPath);
        object? current = run?.GetValue(ListSignInEntry);
        if (current is null)
        {
            ConfigureListSignIn(true);
        }
        else if (current is string previous &&
            string.Equals(previous, BuildSignInCommand(SignInLists.LegacyArgument), StringComparison.OrdinalIgnoreCase))
        {
            // Updating the command alone preserves the user's Windows approval setting.
            using var writableRun = root.OpenSubKey(RunPath, writable: true);
            if (writableRun?.GetValue(ListSignInEntry) is string latest && latest == previous)
            {
                writableRun.SetValue(ListSignInEntry, BuildSignInCommand(SignInLists.Argument), RegistryValueKind.String);
            }
        }
    }

    public void ConfigureListSignIn(bool enabled)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        if (!enabled)
        {
            using var currentRun = root.OpenSubKey(RunPath, writable: true);
            if (currentRun?.GetValue(ListSignInEntry) is string currentCommand &&
                (MatchesSignInCommand(currentCommand, SignInLists.Argument) ||
                MatchesSignInCommand(currentCommand, SignInLists.LegacyArgument)))
            {
                currentRun.DeleteValue(ListSignInEntry, throwOnMissingValue: false);
            }

            return;
        }

        SetSignInCommand(root, SignInLists.Argument);
    }

    public void ScheduleBenchmark()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        SetSignInCommand(root, SignInLists.BenchmarkArgument);
    }

    public void RestoreStartupAfterBenchmark()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var run = root.OpenSubKey(RunPath, writable: true);
        if (run?.GetValue(ListSignInEntry) is string previous && MatchesSignInCommand(previous, SignInLists.BenchmarkArgument))
        {
            run.SetValue(ListSignInEntry, BuildSignInCommand(SignInLists.Argument), RegistryValueKind.String);
        }
    }

    private static void SetSignInCommand(RegistryKey root, string argument)
    {
        string command = BuildSignInCommand(argument);
        if (command.Length > 260 || BuildSignInCommand(SignInLists.Argument).Length > 260)
        {
            throw new InvalidOperationException("Move LoginLineup to a shorter path before enabling Run at sign-in.");
        }

        using var run = root.CreateSubKey(RunPath);
        object? existing = run.GetValue(ListSignInEntry);
        if (existing is not null && (existing is not string previous ||
            !MatchesSignInCommand(previous, SignInLists.Argument) &&
            !MatchesSignInCommand(previous, SignInLists.LegacyArgument) &&
            !MatchesSignInCommand(previous, SignInLists.BenchmarkArgument)))
        {
            throw new InvalidOperationException("The LoginLineup sign-in entry points to another copy of the app.");
        }

        if (argument == SignInLists.Argument && existing is string pending &&
            MatchesSignInCommand(pending, SignInLists.BenchmarkArgument))
        {
            return;
        }

        using var approval = root.OpenSubKey(ApprovalPath + "Run");
        object? state = approval?.GetValue(ListSignInEntry);
        if (state is byte[] { Length: >= 4 } flags && (flags[0] & 1) != 0)
        {
            byte[] updated = BuildApprovalValue(state, enabled: true);
            using var writableApproval = root.CreateSubKey(ApprovalPath + "Run");
            writableApproval.SetValue(ListSignInEntry, updated, RegistryValueKind.Binary);
        }

        if (!Equals(existing, command))
        {
            run.SetValue(ListSignInEntry, command, RegistryValueKind.String);
        }
    }

    private static bool MatchesSignInCommand(string command, string argument) =>
        string.Equals(command, BuildSignInCommand(argument), StringComparison.OrdinalIgnoreCase);

    internal static string BuildSignInCommand(string argument)
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("Windows could not locate LoginLineup.");
        return string.Equals(Path.GetFileName(host), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? $"\"{host}\" \"{typeof(WindowsStartupService).Assembly.Location}\" {argument}"
            : $"\"{host}\" {argument}";
    }

    public void RunNow(StartupApp app) => Launch(app);

    internal int? Launch(StartupApp app)
    {
        if (app is PackagedStartupApp packaged)
        {
            if (string.IsNullOrWhiteSpace(packaged.AppUserModelId))
            {
                throw new InvalidOperationException("Windows did not provide a launchable application for this startup task.");
            }

            return StartupLauncher.Open($@"shell:AppsFolder\{packaged.AppUserModelId}", "");
        }

        var entry = (StartupEntry)app;
        var (hive, view, _) = GetRegistryLocation(entry.Location);
        VerifyEntryStillExists(entry, hive, view);

        if (IsStartupFolder(entry.Location))
        {
            return StartupLauncher.Open(GetEntryLocation(entry), "");
        }

        var target = StartupFileInfo.GetCommandTarget(entry.Command!);
        if (target is not { } command)
        {
            throw new InvalidOperationException("This startup entry has an invalid launch command.");
        }

        return StartupLauncher.Open(command.FileName, command.Arguments);
    }

    public void SetEnabled(StartupApp app, bool enabled)
    {
        if (app is PackagedStartupApp packaged)
        {
            PackagedStartupApps.SetEnabled(packaged, enabled);
            return;
        }

        var entry = (StartupEntry)app;
        var (hive, view, approvalKey) = GetRegistryLocation(entry.Location);
        VerifyEntryStillExists(entry, hive, view);

        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approval = root.CreateSubKey(ApprovalPath + approvalKey);
        object? current = approval.GetValue(entry.EntryName);
        byte[] updated = BuildApprovalValue(current, enabled);
        if (current is not byte[] previous || !updated.AsSpan().SequenceEqual(previous))
        {
            approval.SetValue(entry.EntryName, updated, RegistryValueKind.Binary);
        }
    }

    public bool? ReadEnabled(StartupApp app)
    {
        if (app is PackagedStartupApp packaged)
        {
            return PackagedStartupApps.ReadEnabled(packaged);
        }

        var entry = (StartupEntry)app;
        var (hive, view, approvalKey) = GetRegistryLocation(entry.Location);
        if (!EntryStillExists(entry, hive, view))
        {
            return null;
        }

        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approval = root.OpenSubKey(ApprovalPath + approvalKey);
        return IsEnabled(approval, entry.EntryName);
    }

    public static string GetEntryLocation(StartupEntry entry)
    {
        if (IsStartupFolder(entry.Location))
        {
            return Path.Combine(GetStartupFolder(entry.Location), entry.EntryName);
        }

        string key = entry.Location switch
        {
            StartupLocation.UserRun => @"HKEY_CURRENT_USER\" + RunPath,
            StartupLocation.MachineRun => @"HKEY_LOCAL_MACHINE\" + RunPath,
            StartupLocation.MachineRun32 => @"HKEY_LOCAL_MACHINE\Software\WOW6432Node\" + RunSubkey,
            _ => throw new ArgumentOutOfRangeException(nameof(entry))
        };
        return $"{key}{Environment.NewLine}Value: {entry.Name}";
    }

    public (IReadOnlyList<StartupEntry> Entries, bool IsComplete) ListEntries()
    {
        var entries = new List<StartupEntry>();
        bool isComplete = true;
        foreach (var location in Enum.GetValues<StartupLocation>())
        {
            if (location == StartupLocation.MachineRun32 && !Environment.Is64BitOperatingSystem)
            {
                continue;
            }

            try
            {
                ReadLocation(entries, location);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                isComplete = false;
            }
        }

        return (entries, isComplete);
    }

    public void AddRunEntry(string name, string command, StartupLocation location = StartupLocation.UserRun,
        RegistryValueKind commandKind = RegistryValueKind.String)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (IsStartupFolder(location))
        {
            throw new ArgumentException("Choose a registry startup location.", nameof(location));
        }

        if (commandKind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
        {
            throw new ArgumentOutOfRangeException(nameof(commandKind));
        }

        var (hive, view, _) = GetRegistryLocation(location);
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var run = root.CreateSubKey(RunPath);
        if (run.GetValue(name) is not null)
        {
            throw new InvalidOperationException($"A startup entry named '{name}' already exists at that location.");
        }

        run.SetValue(name, command, commandKind);
    }

    public void AddStartupFile(string sourcePath, StartupLocation location = StartupLocation.UserStartupFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        string fileName = Path.GetFileName(sourcePath);
        string destination = GetStartupFilePath(location, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(sourcePath, destination, overwrite: false);
    }

    public void RemoveEntry(StartupEntry entry)
    {
        if (IsStartupFolder(entry.Location))
        {
            File.Delete(GetStartupFilePath(entry.Location, entry.EntryName));
            return;
        }

        var (hive, view, _) = GetRegistryLocation(entry.Location);
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var run = root.OpenSubKey(RunPath, writable: true);
        object? current = run?.GetValue(entry.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (current is null)
        {
            return;
        }

        if (current is not string command || command != entry.Command ||
            run!.GetValueKind(entry.EntryName) != entry.CommandKind)
        {
            throw new InvalidOperationException("The startup entry has changed since it was listed.");
        }

        run.DeleteValue(entry.EntryName, throwOnMissingValue: false);
    }

    private static void ReadLocation(List<StartupEntry> entries, StartupLocation location)
    {
        var (hive, view, approvalKey) = GetRegistryLocation(location);
        using var approvalRoot = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approval = approvalRoot.OpenSubKey(ApprovalPath + approvalKey);
        if (IsStartupFolder(location))
        {
            ReadStartupFolder(entries, location, approval);
            return;
        }

        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var run = root.OpenSubKey(RunPath);
        if (run is null)
        {
            return;
        }

        foreach (string name in run.GetValueNames())
        {
            if (location == StartupLocation.UserRun && name.Equals(ListSignInEntry, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (run.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command &&
                !string.IsNullOrWhiteSpace(command))
            {
                var entry = new StartupEntry(
                    name.Length == 0 ? "(Default)" : name, IsEnabled(approval, name), location, name,
                    command, run.GetValueKind(name))
                {
                    StartupPolicyLocked = IsPolicyLocked(approval, name)
                };
                entries.Add(StartupFileInfo.WithFileInfo(entry));
            }
        }
    }

    private static void ReadStartupFolder(List<StartupEntry> entries, StartupLocation location, RegistryKey? approval)
    {
        string folder = GetStartupFolder(location);
        if (folder.Length == 0)
        {
            return;
        }

        try
        {
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                string name = Path.GetFileName(path);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var entry = new StartupEntry(
                    Path.GetFileNameWithoutExtension(name), IsEnabled(approval, name), location, name)
                {
                    StartupPolicyLocked = IsPolicyLocked(approval, name)
                };
                entries.Add(StartupFileInfo.WithFileInfo(entry));
            }
        }
        catch (DirectoryNotFoundException)
        {
            // Windows may not have created a Startup folder for this user yet.
        }
    }

    private static bool IsEnabled(RegistryKey? approval, string name)
    {
        // StartupApproved uses even states for enabled entries and odd states for disabled entries.
        return approval?.GetValue(name) is not byte[] { Length: >= 4 } state || (state[0] & 1) == 0;
    }

    private static bool IsPolicyLocked(RegistryKey? approval, string name) =>
        approval?.GetValue(name) is byte[] { Length: >= 4 } state &&
        BinaryPrimitives.ReadUInt32LittleEndian(state) > 7;

    private static byte[] BuildApprovalValue(object? current, bool enabled)
    {
        const int stateSize = sizeof(uint) + sizeof(long);
        byte[] state = current switch
        {
            null => new byte[stateSize],
            byte[] data when data.Length == stateSize => (byte[])data.Clone(),
            _ => throw new InvalidOperationException("Windows returned an unrecognized startup setting.")
        };
        uint flags = current is null ? 2u : BinaryPrimitives.ReadUInt32LittleEndian(state);
        if (flags > 7)
        {
            throw new InvalidOperationException("Windows has locked this startup setting or uses an unrecognized status.");
        }

        if (current is not null && ((flags & 1) == 0) == enabled)
        {
            return state;
        }

        // The low flag bit records whether the entry is disabled. The remaining
        // flags belong to Windows. The FILETIME records when it was disabled.
        BinaryPrimitives.WriteUInt32LittleEndian(state, enabled ? flags & ~1u : flags | 1u);
        BinaryPrimitives.WriteInt64LittleEndian(state.AsSpan(sizeof(uint)), enabled ? 0 : DateTime.UtcNow.ToFileTimeUtc());
        return state;
    }

    private static void VerifyEntryStillExists(StartupEntry entry, RegistryHive hive, RegistryView view)
    {
        if (!EntryStillExists(entry, hive, view))
        {
            throw new InvalidOperationException("This startup entry has changed or been removed. Reopen LoginLineup to refresh the list.");
        }
    }

    private static bool EntryStillExists(StartupEntry entry, RegistryHive hive, RegistryView view)
    {
        if (IsStartupFolder(entry.Location))
        {
            string path = GetStartupFilePath(entry.Location, entry.EntryName);
            try
            {
                return (File.GetAttributes(path) & FileAttributes.Directory) == 0;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
        }

        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var run = root.OpenSubKey(RunPath);
        return run?.GetValue(entry.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command &&
            command == entry.Command && run.GetValueKind(entry.EntryName) == entry.CommandKind;
    }

    private static bool IsStartupFolder(StartupLocation location) =>
        location is StartupLocation.UserStartupFolder or StartupLocation.CommonStartupFolder;

    private static string GetStartupFolder(StartupLocation location) => Environment.GetFolderPath(location switch
    {
        StartupLocation.UserStartupFolder => Environment.SpecialFolder.Startup,
        StartupLocation.CommonStartupFolder => Environment.SpecialFolder.CommonStartup,
        _ => throw new ArgumentException("Choose a Startup folder location.", nameof(location))
    }, Environment.SpecialFolderOption.DoNotVerify);

    private static string GetStartupFilePath(StartupLocation location, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.EndsWith('.') || fileName.EndsWith(' ') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A startup entry requires a valid file name.", nameof(fileName));
        }

        string folder = GetStartupFolder(location);
        if (folder.Length == 0)
        {
            throw new DirectoryNotFoundException("Windows did not provide a path for the Startup folder.");
        }

        return Path.Combine(folder, fileName);
    }

    private static (RegistryHive Hive, RegistryView View, string ApprovalKey) GetRegistryLocation(StartupLocation location) =>
        location switch
        {
            StartupLocation.UserRun => (RegistryHive.CurrentUser, RegistryView.Registry64, "Run"),
            StartupLocation.MachineRun => (RegistryHive.LocalMachine, RegistryView.Registry64, "Run"),
            StartupLocation.MachineRun32 when Environment.Is64BitOperatingSystem =>
                (RegistryHive.LocalMachine, RegistryView.Registry32, "Run32"),
            StartupLocation.UserStartupFolder => (RegistryHive.CurrentUser, RegistryView.Registry64, "StartupFolder"),
            StartupLocation.CommonStartupFolder => (RegistryHive.LocalMachine, RegistryView.Registry64, "StartupFolder"),
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        };
}
