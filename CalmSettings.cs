using System.Diagnostics;
using System.Text.Json;

namespace LoginLineup;

internal sealed record CalmSettings
{
    public const int MinimumCpuWaitMs = 1_000;
    public const int MinimumTimeoutSeconds = 2;
    public const int MaximumTimeoutSeconds = 3_600;
    public const int MaximumCpuWaitMs = MaximumTimeoutSeconds * 1000 - 1;
    public const int MaximumMemoryMb = 1_048_576;

    public int CpuWaitMs { get; init; } = 1_000;
    public int CpuThresholdPercent { get; init; } = 20;
    public int MinimumMemoryMb { get; init; } = 512;
    public int TimeoutSeconds { get; init; } = 30;
    public bool UseBenchmark { get; init; }
}

internal sealed class CalmSettingsStore(string? path = null)
{
    private readonly string settingsPath = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LoginLineup", "calm-settings.json");

    public CalmSettings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<CalmSettings>(File.ReadAllText(settingsPath)) ?? new();
            int timeout = Math.Clamp(settings.TimeoutSeconds, CalmSettings.MinimumTimeoutSeconds, CalmSettings.MaximumTimeoutSeconds);
            return settings with
            {
                CpuWaitMs = Math.Clamp(settings.CpuWaitMs, CalmSettings.MinimumCpuWaitMs, timeout * 1000 - 1),
                CpuThresholdPercent = Math.Clamp(settings.CpuThresholdPercent, 1, 100),
                MinimumMemoryMb = Math.Clamp(settings.MinimumMemoryMb, 0, CalmSettings.MaximumMemoryMb),
                TimeoutSeconds = timeout
            };
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            Trace.TraceWarning($"Could not read Wait for Calm options. {error.Message}");
            return new();
        }
    }

    public void Save(CalmSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        string temporaryPath = $"{settingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings));
            File.Move(temporaryPath, settingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
