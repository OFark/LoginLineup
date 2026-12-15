using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace LoginLineup;

internal sealed record StartupListItem(string Key, string Name)
{
    public StartupOwnership? Ownership { get; init; }

    public static StartupListItem FromApp(StartupApp app) => app switch
    {
        StartupEntry entry => new($"{entry.Location}:{entry.EntryName}", entry.Name),
        PackagedStartupApp packaged => new($"Package:{packaged.PackageFamilyName}:{packaged.TaskId}", packaged.Name),
        _ => throw new ArgumentOutOfRangeException(nameof(app))
    };
}

internal sealed record StartupOwnership(StartupApp App, bool WasEnabled);
internal sealed record StartupStateChange(StartupApp App, bool Before, bool After);
internal sealed record StartupListSave(IReadOnlyList<StartupList> Lists, IReadOnlyList<StartupStateChange> Changes);

internal sealed record StartupList(Guid Id, string Name, bool RunAtSignIn, IReadOnlyList<StartupListItem> Items)
{
    public const int DefaultAutoStartSeconds = 10;
    public const int MaxAutoStartSeconds = 3600;

    public int? AutoStartSeconds { get; init; }
    public bool WaitForCalm { get; init; }

    internal bool IsSignInChoice => !RunAtSignIn && Items.Count > 0;
}

internal sealed class StartupListStore
{
    private sealed record OwnershipJournal(string UpdatedSettings, IReadOnlyList<StartupStateChange> Changes);

    private readonly IWindowsStartupSettings startupService;
    private readonly string settingsPath;
    private string? loadedSettings;

    public StartupListStore(IWindowsStartupSettings startupService, string? path = null)
    {
        this.startupService = startupService;
        settingsPath = path ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "LoginLineup", "startup-lists.json");
    }

    private string JournalPath => settingsPath + ".ownership-pending";

    public IReadOnlyList<StartupList> Load() => WithSettingsLock(() =>
    {
        RecoverOwnership();
        loadedSettings = ReadSettings();
        return NormalizeSignInOptions(ParseSettings(loadedSettings));
    });

    public StartupListSave Save(IReadOnlyList<StartupList> lists, IReadOnlyDictionary<string, StartupApp> apps) =>
        WithSettingsLock(() => SaveLocked(NormalizeSignInOptions(lists), apps));

    private static T WithSettingsLock<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, @"LocalLoginLineup.StartupLists.Settings");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
            {
                throw new IOException("Another LoginLineup window is saving lists. Try again.");
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous writer exited before releasing the lock.
        }

        try
        {
            return action();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    public void EnsureSignInRegistration(IReadOnlyList<StartupList> lists)
    {
        WithSettingsLock(() =>
        {
            if (ReadSettings() == loadedSettings)
            {
                if (NeedsSignInRegistration(lists))
                {
                    startupService.EnsureListSignInRegistered();
                }
                else if (ParseSettings(loadedSettings).Any(list => list.RunAtSignIn))
                {
                    RemoveSignInHook();
                }
            }

            return true;
        });
    }

    private static bool NeedsSignInRegistration(IEnumerable<StartupList> lists) =>
        lists.Any(list => list.Items.Count > 0);

    private StartupListSave SaveLocked(IReadOnlyList<StartupList> lists, IReadOnlyDictionary<string, StartupApp> apps)
    {
        RecoverOwnership();
        if (ReadSettings() != loadedSettings)
        {
            throw new IOException("The lists changed in another LoginLineup window. Reopen this window to reload them.");
        }

        var previous = ParseSettings(loadedSettings);
        bool wasEnabled = NeedsSignInRegistration(previous);
        bool isEnabled = NeedsSignInRegistration(lists);
        var (updatedLists, states, acquired) = PlanOwnership(previous, lists, apps);
        var changes = states.Where(state => state.Before != state.After).ToArray();
        string updated = JsonSerializer.Serialize(updatedLists, new JsonSerializerOptions { WriteIndented = true });
        if (isEnabled && (!wasEnabled || acquired))
        {
            startupService.ConfigureListSignIn(true);
        }

        try
        {
            if (changes.Length > 0)
            {
                // The journal makes an interrupted assignment recoverable before the next list load.
                WriteAtomically(JournalPath, JsonSerializer.Serialize(new OwnershipJournal(updated, changes)));
                foreach (var change in changes)
                {
                    startupService.SetEnabled(change.App, change.After);
                }
            }

            WriteAtomically(settingsPath, updated);
        }
        catch (Exception error) when (IsStartupError(error))
        {
            try
            {
                RecoverOwnership();
            }
            catch (Exception recoveryError) when (IsStartupError(recoveryError))
            {
                throw new IOException(
                    $"Could not save the lists or finish restoring Windows startup settings. Reopen LoginLineup to retry. {recoveryError.Message}",
                    new AggregateException(error, recoveryError));
            }

            if (isEnabled && !wasEnabled)
            {
                RemoveSignInHook();
            }

            throw;
        }

        loadedSettings = updated;
        if (changes.Length > 0)
        {
            try
            {
                File.Delete(JournalPath);
            }
            catch (Exception error) when (IsStartupError(error))
            {
                Trace.TraceWarning($"Could not remove the completed startup settings journal. {error.Message}");
            }
        }

        if (!isEnabled && (wasEnabled || previous.Any(list => list.RunAtSignIn)))
        {
            RemoveSignInHook();
        }

        return new StartupListSave(updatedLists, states);
    }

    private (IReadOnlyList<StartupList> Lists, IReadOnlyList<StartupStateChange> Changes, bool Acquired) PlanOwnership(
        IReadOnlyList<StartupList> previous, IReadOnlyList<StartupList> lists, IReadOnlyDictionary<string, StartupApp> apps)
    {
        var before = GroupItemsByKey(previous);
        var after = GroupItemsByKey(lists);
        var ownership = new Dictionary<string, StartupOwnership>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<StartupStateChange>();
        bool acquired = false;

        foreach (var copies in after)
        {
            string key = copies.Key;
            if (before.Contains(key))
            {
                if (before[key].FirstOrDefault(copy => copy.Ownership is not null)?.Ownership is { } existing)
                {
                    ownership.Add(key, existing);
                }

                continue;
            }

            if (!apps.TryGetValue(key, out var app))
            {
                throw new InvalidOperationException($"Windows startup information for {copies.First().Name} is unavailable.");
            }

            bool wasEnabled = startupService.ReadEnabled(app) ??
                (app is PackagedStartupApp ? false : throw new InvalidOperationException(
                    $"The Windows startup entry for {app.Name} changed. Reopen LoginLineup and try again."));
            ownership.Add(key, new StartupOwnership(app, wasEnabled));
            acquired = true;
            changes.Add(new StartupStateChange(app, wasEnabled, After: false));
        }

        foreach (var copies in before)
        {
            string key = copies.Key;
            if (after.Contains(key) || copies.FirstOrDefault(copy => copy.Ownership is not null)?.Ownership is not { } saved)
            {
                continue;
            }

            bool isAvailable = apps.TryGetValue(key, out var currentApp);
            StartupApp app = currentApp ?? saved.App;
            bool? currentState = startupService.ReadEnabled(app);
            if (currentState is null && isAvailable && app is PackagedStartupApp)
            {
                currentState = false;
            }

            if (currentState is bool enabled)
            {
                changes.Add(new StartupStateChange(app, enabled, saved.WasEnabled));
            }
        }

        var updated = lists.Select(list => list with
        {
            Items = list.Items.Select(item => item with { Ownership = ownership.GetValueOrDefault(item.Key) }).ToArray()
        }).ToArray();
        return (updated, changes, acquired);
    }

    private static ILookup<string, StartupListItem> GroupItemsByKey(IEnumerable<StartupList> lists) =>
        lists.SelectMany(list => list.Items).ToLookup(item => item.Key, StringComparer.OrdinalIgnoreCase);

    private void RecoverOwnership()
    {
        string? pending = ReadIfPresent(JournalPath);
        if (pending is null)
        {
            return;
        }

        var journal = JsonSerializer.Deserialize<OwnershipJournal>(pending) ??
            throw new IOException("The pending Windows startup settings could not be read.");
        if (ReadSettings() != journal.UpdatedSettings)
        {
            foreach (var change in journal.Changes.Reverse())
            {
                if (startupService.ReadEnabled(change.App) == change.After)
                {
                    startupService.SetEnabled(change.App, change.Before);
                }
            }
        }

        File.Delete(JournalPath);
    }

    internal static void WriteAtomically(string path, string content)
    {
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private void RemoveSignInHook()
    {
        try
        {
            startupService.ConfigureListSignIn(false);
        }
        catch (Exception error) when (IsStartupError(error))
        {
            Trace.TraceWarning($"Could not remove the LoginLineup sign-in entry. {error.Message}");
        }
    }

    private static IReadOnlyList<StartupList> ParseSettings(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<StartupList[]>(json) ?? [];

    private static IReadOnlyList<StartupList> NormalizeSignInOptions(IEnumerable<StartupList> lists) =>
        lists.Select(list => list.Items.Count == 0
            ? list with { RunAtSignIn = false, AutoStartSeconds = null }
            : list.RunAtSignIn && list.AutoStartSeconds.HasValue ? list with { AutoStartSeconds = null } : list)
            .ToArray();

    private string? ReadSettings() => ReadIfPresent(settingsPath);

    private static string? ReadIfPresent(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal static bool IsStartupError(Exception error) => error is IOException or UnauthorizedAccessException or
        SecurityException or InvalidOperationException or Win32Exception or JsonException or TimeoutException;
}

internal static class SignInLists
{
    public const string Argument = "/startup";
    public const string BenchmarkArgument = "/bench";
    public const string LegacyArgument = "--run-startup-lists";
    private const string SignInMutex = @"LocalLoginLineup.StartupLists.SignIn";
    private const string PreferencesKey = @"HKEY_CURRENT_USER\Software\LoginLineup";
    private const string AutomaticallyCloseValue = "AutomaticallyCloseStartup";

    public static void Run()
    {
        using var mutex = new Mutex(true, SignInMutex, out bool firstRunner);
        if (!firstRunner)
        {
            return;
        }

        try
        {
            var service = new WindowsStartupService();
            var lists = new StartupListStore(service).Load().Where(list => list.Items.Count > 0).ToArray();
            if (lists.Length == 0)
            {
                return;
            }

            var apps = ReadApps(service, lists.SelectMany(list => list.Items)
                .Any(item => item.Key.StartsWith("Package:", StringComparison.Ordinal)));

            bool automaticallyClose = ReadAutomaticallyClose();
            using var prompt = new StartupModePrompt(lists, apps, service.RunNow, automaticallyClose,
                new CalmSettingsStore().Load(), new BenchmarkResults().Load());
            Application.Run(prompt);
            if (prompt.AutomaticallyClose != automaticallyClose)
            {
                SaveAutomaticallyClose(prompt.AutomaticallyClose);
            }
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            Trace.TraceWarning($"Could not run the saved startup lists. {error.Message}");
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    public static bool RunBenchmark()
    {
        using var mutex = new Mutex(true, SignInMutex, out bool firstRunner);
        if (!firstRunner)
        {
            return false;
        }

        var service = new WindowsStartupService();
        try
        {
            var lists = new StartupListStore(service).Load();
            IReadOnlyList<StartupBenchmark.Target> targets = [];
            if (lists.Any(list => list.Items.Count > 0))
            {
                var apps = ReadApps(service, lists.SelectMany(list => list.Items)
                    .Any(item => item.Key.StartsWith("Package:", StringComparison.Ordinal)));
                targets = StartupBenchmark.OrderTargets(lists, apps);
            }
            using var benchmark = new BenchmarkPrompt(targets, service.Launch, new CalmSettingsStore().Load(), new BenchmarkResults());
            benchmark.ShowDialog();
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            MessageBox.Show(error.Message, "Couldn’t run benchmark", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            try
            {
                service.RestoreStartupAfterBenchmark();
            }
            catch (Exception error) when (StartupListStore.IsStartupError(error))
            {
                MessageBox.Show(error.Message, "Couldn’t restore normal sign-in", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }

        return true;
    }

    private static List<StartupApp> ReadApps(WindowsStartupService service, bool includePackages)
    {
        var (desktopEntries, _) = service.ListEntries();
        var apps = new List<StartupApp>(desktopEntries);
        if (includePackages)
        {
            try
            {
                apps.AddRange(service.ListPackagedAppsAsync().GetAwaiter().GetResult());
            }
            catch (Exception error) when (StartupListStore.IsStartupError(error))
            {
                Trace.TraceWarning($"Could not read packaged startup apps. {error.Message}");
            }
        }

        return apps;
    }

    private static bool ReadAutomaticallyClose()
    {
        try
        {
            return Registry.GetValue(PreferencesKey, AutomaticallyCloseValue, 1) is not 0;
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            Trace.TraceWarning($"Could not read the startup window preference. {error.Message}");
            return true;
        }
    }

    private static void SaveAutomaticallyClose(bool enabled)
    {
        try
        {
            Registry.SetValue(PreferencesKey, AutomaticallyCloseValue, enabled ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            Trace.TraceWarning($"Could not save the startup window preference. {error.Message}");
        }
    }
}
