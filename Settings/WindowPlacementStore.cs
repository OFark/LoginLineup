using System.Diagnostics;
using System.Security;
using System.Text.Json;

namespace LoginLineup;

internal sealed class WindowPlacementStore(string? path = null)
{
    private readonly string settingsPath = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LoginLineup", "window-placement.json");

    private sealed record Placement(int X, int Y, int Width, int Height, bool Maximized);

    public void Restore(Form form)
    {
        Placement? placement;
        try
        {
            if (!File.Exists(settingsPath))
            {
                return;
            }

            placement = JsonSerializer.Deserialize<Placement>(File.ReadAllText(settingsPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            Trace.TraceWarning($"Could not read the saved window placement. {error.Message}");
            return;
        }

        if (placement is not { Width: > 0, Height: > 0 })
        {
            return;
        }

        var saved = new Rectangle(placement.X, placement.Y, placement.Width, placement.Height);
        Rectangle workingArea = Screen.FromRectangle(saved).WorkingArea;
        form.StartPosition = FormStartPosition.Manual;
        form.Bounds = FitToWorkingArea(saved, workingArea, form.MinimumSize);
        if (placement.Maximized)
        {
            form.WindowState = FormWindowState.Maximized;
        }
    }

    public void Save(Form form, FormWindowState lastVisibleState)
    {
        var state = form.WindowState;
        Rectangle bounds = state == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        bool maximized = state == FormWindowState.Maximized ||
            state == FormWindowState.Minimized && lastVisibleState == FormWindowState.Maximized;
        var placement = new Placement(bounds.X, bounds.Y, bounds.Width, bounds.Height, maximized);
        string temporaryPath = $"{settingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            try
            {
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(placement));
                File.Move(temporaryPath, settingsPath, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning($"Could not save the window placement. {error.Message}");
        }
    }

    private static Rectangle FitToWorkingArea(Rectangle bounds, Rectangle workingArea, Size minimumSize)
    {
        int width = Math.Max(minimumSize.Width, Math.Min(bounds.Width, workingArea.Width));
        int height = Math.Max(minimumSize.Height, Math.Min(bounds.Height, workingArea.Height));
        int x = Math.Clamp(bounds.X, workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - width));
        int y = Math.Clamp(bounds.Y, workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - height));
        return new Rectangle(x, y, width, height);
    }
}
