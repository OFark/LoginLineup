using System.Diagnostics;
using System.Text.Json;

namespace LoginLineup;

internal enum BenchmarkOutcome { Calm, TimedOut, Failed }

internal sealed record BenchmarkResult(
    BenchmarkOutcome Outcome, int ElapsedMs, long? PrivateRamBytes, long? PeakPrivateRamBytes,
    double? CpuSeconds, int? Threads, int Rebounds, bool ProcessObserved, bool CalmBaseline, CalmSettings Settings,
    DateTimeOffset RecordedAt, string? Error = null)
{
    public string Summary => Outcome switch
    {
        BenchmarkOutcome.Calm => $"{ElapsedMs / 1000.0:F1} s · {MemoryText(PrivateRamBytes)}",
        BenchmarkOutcome.TimedOut => "Timed out",
        _ => "Launch failed"
    };

    public string Details => Error ?? $"{(Outcome == BenchmarkOutcome.Calm ? "Time to calm" : "Calm not reached within")} " +
        $"{ElapsedMs / 1000.0:F1} s\nPrivate RAM {(Outcome == BenchmarkOutcome.Calm ? "at calm" : "at timeout")}: {MemoryText(PrivateRamBytes)}" +
        $"\nPeak sampled RAM: {MemoryText(PeakPrivateRamBytes)}\nCPU time: {CpuSeconds?.ToString("F2") ?? "—"} s" +
        $"\nThreads: {Threads?.ToString() ?? "—"}\nRebounds: {Rebounds}" +
        $"\nBaseline: {(CalmBaseline ? "Calm" : "Timed out")}" +
        $"\nProcess observed: {(ProcessObserved ? "Yes" : "No")}\nRecorded {RecordedAt.ToLocalTime():g}";

    public static string MemoryText(long? bytes) => bytes is long amount ? $"{amount / (1024.0 * 1024):F0} MB" : "—";
}

internal sealed class BenchmarkResults(string? path = null)
{
    private readonly string resultsPath = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LoginLineup", "benchmark-results.json");

    public Dictionary<string, BenchmarkResult> Load()
    {
        var results = new Dictionary<string, BenchmarkResult>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, BenchmarkResult>>(File.ReadAllText(resultsPath));
            if (saved is not null)
            {
                foreach (var (key, result) in saved)
                {
                    if (result is not null)
                    {
                        results[key] = result;
                    }
                }
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // No benchmark has been saved yet.
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            Trace.TraceWarning($"Could not read benchmark results. {error.Message}");
        }

        return results;
    }

    public void Save(Dictionary<string, BenchmarkResult> results) =>
        StartupListStore.WriteAtomically(resultsPath, JsonSerializer.Serialize(results));

    public static TimeSpan? LearnedDelay(IReadOnlyDictionary<string, BenchmarkResult> results, string key, CalmSettings settings) =>
        results.TryGetValue(key, out var result) && result is
            { Outcome: BenchmarkOutcome.Calm, ProcessObserved: true, CalmBaseline: true, ElapsedMs: > 0 }
            ? TimeSpan.FromMilliseconds(Math.Min(result.ElapsedMs, settings.TimeoutSeconds * 1000))
            : null;
}
