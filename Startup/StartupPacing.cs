using System.Diagnostics;

namespace LoginLineup;

internal sealed class StartupPacing(CalmSettings settings, IReadOnlyDictionary<string, BenchmarkResult> results)
{
    private (StartupApp App, long LaunchTimestamp, TimeSpan? Delay)? previous;
    private bool hasLaunched;

    public string Describe(StartupApp app, bool waitForCalm)
    {
        if (!waitForCalm)
        {
            return "—";
        }

        return settings.UseBenchmark && DelayFor(app) is { } delay
            ? $"{delay.TotalSeconds:F1} s after launch"
            : "Live test";
    }

    public async Task BeforeLaunchAsync(StartupApp app, bool waitForCalm, Action<string>? report = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!settings.UseBenchmark || !hasLaunched)
        {
            if (waitForCalm)
            {
                await SystemCalm.WaitAsync(app.Name, settings, report, token);
            }

            return;
        }

        if (previous is not { } started)
        {
            return;
        }

        previous = null;
        if (started.Delay is not { } duration)
        {
            await SystemCalm.WaitAsync(started.App.Name, settings, report, token);
            return;
        }

        var remaining = duration - Stopwatch.GetElapsedTime(started.LaunchTimestamp);
        if (remaining > TimeSpan.Zero)
        {
            report?.Invoke("Waiting · benchmark delay");
            await Task.Delay(remaining, token);
        }
    }

    public void Launched(StartupApp app, bool waitForCalm, long timestamp)
    {
        hasLaunched = true;
        if (settings.UseBenchmark && waitForCalm)
        {
            previous = (app, timestamp, DelayFor(app));
        }
    }

    private TimeSpan? DelayFor(StartupApp app) => BenchmarkResults.LearnedDelay(results, StartupListItem.FromApp(app).Key, settings);
}
