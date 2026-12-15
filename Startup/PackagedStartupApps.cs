using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace LoginLineup;

internal sealed record PackagedStartupApp(
    string Name, bool IsEnabled, string PackageFamilyName, string TaskId) : StartupApp(Name, IsEnabled)
{
    public string? AppUserModelId { get; init; }
}

internal static class PackagedStartupApps
{
    private const string SystemAppDataPath =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    // StartupTask.GetForCurrentPackageAsync only returns tasks for the calling package.
    // Read other packages' declared tasks and their per-user state for the inventory.
    private const string Query = $$"""
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $appNames = @{}
        foreach ($app in Get-StartApps -ErrorAction SilentlyContinue) {
            $appNames[$app.AppID] = $app.Name
        }
        $stateRoot = 'HKCU:\{{SystemAppDataPath}}'
        $apps = @(foreach ($package in Get-AppxPackage) {
            $manifest = Get-AppxPackageManifest -Package $package.PackageFullName -ErrorAction SilentlyContinue
            if ($null -eq $manifest) { continue }

            $publisherNode = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='PublisherDisplayName']")
            $publisher = $publisherNode.InnerText
            if (!$publisher -or $publisher.StartsWith('ms-resource:')) { $publisher = $package.Publisher }

            foreach ($extension in $manifest.SelectNodes("//*[local-name()='Extension' and @Category='windows.startupTask']")) {
                foreach ($task in $extension.SelectNodes("*[local-name()='StartupTask']")) {
                    $application = $extension.SelectSingleNode("ancestor::*[local-name()='Application'][1]")
                    $appId = $null
                    if ($application -and $application.GetAttribute('Id')) {
                        $appId = $package.PackageFamilyName + '!' + $application.GetAttribute('Id')
                    }
                    $name = $task.GetAttribute('DisplayName')
                    if (!$name -or $name.StartsWith('ms-resource:')) {
                        $name = $package.Name
                        if ($appId -and $appNames.ContainsKey($appId)) { $name = $appNames[$appId] }
                    }

                    $taskId = $task.GetAttribute('TaskId')
                    if (!$taskId) { continue }
                    $executable = $extension.GetAttribute('Executable')
                    if (!$executable -and $application) { $executable = $application.GetAttribute('Executable') }
                    $filePath = $package.InstallLocation
                    if ($filePath -and $executable -and ![IO.Path]::IsPathRooted($executable)) {
                        $filePath = [IO.Path]::Combine($filePath, $executable)
                    }

                    $statePath = Join-Path (Join-Path $stateRoot $package.PackageFamilyName) $taskId
                    $state = Get-ItemPropertyValue -LiteralPath $statePath -Name State -ErrorAction SilentlyContinue
                    @{
                        Name = $name
                        IsEnabled = $state -in 2, 4
                        StartupPolicyLocked = $state -in 3, 4
                        PackageFamilyName = $package.PackageFamilyName
                        TaskId = $taskId
                        AppUserModelId = $appId
                        Publisher = $publisher
                        FilePath = $filePath
                    }
                }
            }
        })
        ConvertTo-Json -InputObject $apps -Compress
        """;

    private static string GetTaskStatePath(PackagedStartupApp app)
    {
        if (string.IsNullOrWhiteSpace(app.PackageFamilyName) || string.IsNullOrWhiteSpace(app.TaskId) ||
            app.PackageFamilyName.Contains('\\') || app.TaskId.Contains('\\') ||
            app.PackageFamilyName.Contains('\0') || app.TaskId.Contains('\0'))
        {
            throw new InvalidOperationException("Windows returned an invalid package startup task.");
        }

        return $@"{SystemAppDataPath}\{app.PackageFamilyName}\{app.TaskId}";
    }

    public static bool? ReadEnabled(PackagedStartupApp app)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var task = root.OpenSubKey(GetTaskStatePath(app));
        return task?.GetValue("State") switch
        {
            null => null,
            int state when state is >= 0 and <= 4 => state is 2 or 4,
            _ => throw new InvalidOperationException("Windows returned an unrecognized package startup status.")
        };
    }

    public static void SetEnabled(PackagedStartupApp app, bool enabled)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var task = root.CreateSubKey(GetTaskStatePath(app));
        int state = task.GetValue("State") switch
        {
            null => 0,
            int value => value,
            _ => throw new InvalidOperationException("Windows returned an unrecognized package startup setting.")
        };
        if (state is 3 or 4)
        {
            throw new InvalidOperationException("This startup task is controlled by Windows policy.");
        }

        if (state is < 0 or > 2)
        {
            throw new InvalidOperationException("Windows returned an unrecognized package startup status.");
        }

        if ((state == 2) == enabled)
        {
            return;
        }

        if (enabled)
        {
            task.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
        }
        else
        {
            task.SetValue("LastDisabledTime", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.QWord);
        }

        task.SetValue("State", enabled ? 2 : 1, RegistryValueKind.DWord);
    }

    public static async Task<IReadOnlyList<StartupApp>> ListAsync()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Query)));

        using var process = Process.Start(startInfo) ?? throw new IOException("The packaged startup query could not start.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new IOException("Windows could not list packaged startup apps.");
            }

            return JsonSerializer.Deserialize<PackagedStartupApp[]>(output) ?? [];
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            throw new TimeoutException("Windows took too long to list packaged startup apps.");
        }
    }
}
