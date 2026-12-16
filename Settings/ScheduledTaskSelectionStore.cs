using System.Text.Json;

namespace LoginLineup;

internal sealed class ScheduledTaskSelectionStore(string? path = null)
{
    private readonly string settingsPath = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LoginLineup", "scheduled-tasks.json");

    public HashSet<string> Load()
    {
        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(settingsPath)) ?? [];
            return new HashSet<string>(paths.Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Save(IEnumerable<string> paths)
    {
        string tempPath = $"{settingsPath}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(paths.Order(StringComparer.OrdinalIgnoreCase)));
            File.Move(tempPath, settingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
