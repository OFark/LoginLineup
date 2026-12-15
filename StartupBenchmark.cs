namespace LoginLineup;

internal static class StartupBenchmark
{
    internal sealed record Target(string Key, StartupApp App, string? SkipReason);
    private static readonly TimeSpan ConfirmationWindow = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<Target> OrderTargets(IEnumerable<StartupList> lists, IEnumerable<StartupApp> apps)
    {
        var available = new Dictionary<string, StartupApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            available.TryAdd(StartupListItem.FromApp(app).Key, app);
        }

        var ordered = new List<Target>();
        foreach (string key in lists.SelectMany(list => list.Items).Select(item => item.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (available.TryGetValue(key, out var app))
            {
                string? skip = app.StartupPolicyLocked ? "Blocked by policy" : app.IsEnabled ? "Starts with Windows" : app switch
                {
                    PackagedStartupApp packaged when string.IsNullOrWhiteSpace(packaged.AppUserModelId) => "Unavailable",
                    StartupEntry { Location: not (StartupLocation.UserStartupFolder or StartupLocation.CommonStartupFolder) } entry
                        when string.IsNullOrWhiteSpace(entry.Command) || StartupFileInfo.GetCommandTarget(entry.Command) is null => "Unavailable",
                    _ => null
                };
                ordered.Add(new Target(key, app, skip));
            }
        }

        return ordered;
    }

    public static async Task<BenchmarkResult?> MeasureAsync(StartupApp app, Func<StartupApp, int?> launch,
        CalmSettings settings, Action<string> report, CancellationToken token)
    {
        bool calmBaseline = await SystemCalm.WaitAsync(app.Name, settings,
            message => report($"Baseline · {message}"), token);
        report("Checking whether the app is already running");
        var running = await Task.Run(() => StartupListActions.ReadRunningStatus([app]), token);
        if (running.GetValueOrDefault(StartupListItem.FromApp(app).Key) == true)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        var processes = new StartupListActions.BenchmarkProcesses(app);
        report("Launching");
        var sampler = new SystemCalm.Sampler(settings);
        var starting = StartupListActions.RunOnStaAsync(() => launch(app));
        var timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        var requiredCalm = TimeSpan.FromMilliseconds(settings.CpuWaitMs);
        (TimeSpan Time, StartupListActions.BenchmarkUsage Usage, bool ProcessObserved)? candidate = null;
        StartupListActions.BenchmarkUsage usage = default;
        long? peak = null;
        int rebounds = 0;
        try
        {
            do
            {
                var sample = await sampler.NextAsync(token, candidate is { } pending ? pending.Time + ConfirmationWindow : timeout);
                int? pid = starting.IsCompleted ? await starting : null;
                usage = await Task.Run(() => processes.Read(pid), token);
                if (usage.PrivateRamBytes is long ram && (peak is null || ram > peak))
                {
                    peak = ram;
                }

                if (candidate is { } ready)
                {
                    if (sample.CalmFor == TimeSpan.Zero)
                    {
                        rebounds++;
                        candidate = null;
                    }
                    else if (!ready.ProcessObserved && processes.HasSeenProcess && sample.Elapsed <= timeout)
                    {
                        // A delayed process appeared after the first calm reading. Confirm again from its arrival.
                        candidate = (sample.Elapsed, usage, true);
                    }
                    else if (sample.Elapsed >= ready.Time + ConfirmationWindow)
                    {
                        return Result(BenchmarkOutcome.Calm, ready.Time, ready.Usage, ready.ProcessObserved);
                    }
                }
                else if (starting.IsCompletedSuccessfully && sample.Elapsed <= timeout && sample.CalmFor >= requiredCalm)
                {
                    candidate = (sample.Elapsed, usage, processes.HasSeenProcess);
                }

                report(candidate is not null ? "Confirming calm · 2 second check" : sample.Status);
            } while (candidate is not null || sampler.Elapsed < timeout);

            await starting.WaitAsync(token);
            return Result(BenchmarkOutcome.TimedOut, timeout, usage, processes.HasSeenProcess);
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            return Result(BenchmarkOutcome.Failed, sampler.Elapsed, usage, processes.HasSeenProcess, error.Message);
        }

        BenchmarkResult Result(BenchmarkOutcome outcome, TimeSpan duration, StartupListActions.BenchmarkUsage measured,
            bool processObserved, string? error = null) =>
            new(outcome, (int)Math.Ceiling(duration.TotalMilliseconds), measured.PrivateRamBytes, peak, measured.CpuSeconds,
                measured.Threads, rebounds, processObserved, calmBaseline, settings, DateTimeOffset.Now, error);
    }
}
