using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LoginLineup;

internal static class WebSearch
{
    private const uint AssocIsProtocol = 0x1000;
    private const uint AssocExecutable = 2;

    public static bool TryOpenDefaultSearch(string query)
    {
        var startInfo = CreateSearchStartInfo(GetDefaultBrowserPath(), query);
        if (startInfo is null)
        {
            return false;
        }

        try
        {
            using Process? browser = Process.Start(startInfo);
            return browser is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    public static void OpenGoogle(string query)
    {
        string url = "https://www.google.com/search?q=" + Uri.EscapeDataString(query);
        using Process? browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static ProcessStartInfo? CreateSearchStartInfo(string? browserPath, string query)
    {
        if (browserPath is null || !Path.IsPathFullyQualified(browserPath))
        {
            return null;
        }

        var startInfo = new ProcessStartInfo(browserPath) { UseShellExecute = false };
        switch (Path.GetFileName(browserPath).ToLowerInvariant())
        {
            case "firefox.exe":
                startInfo.ArgumentList.Add("--search");
                startInfo.ArgumentList.Add(query);
                break;
            case "chrome.exe":
            case "chromium.exe":
            case "msedge.exe":
            case "brave.exe":
            case "vivaldi.exe":
                startInfo.ArgumentList.Add("? " + query);
                break;
            default:
                return null;
        }

        return startInfo;
    }

    private static string? GetDefaultBrowserPath()
    {
        uint length = 0;
        const int bufferSizeReturned = 1;
        if (AssocQueryString(AssocIsProtocol, AssocExecutable, "https", "open", null, ref length) != bufferSizeReturned ||
            length == 0)
        {
            return null;
        }

        var path = new StringBuilder((int)length);
        return AssocQueryString(AssocIsProtocol, AssocExecutable, "https", "open", path, ref length) == 0
            ? path.ToString()
            : null;
    }

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryString(
        uint flags, uint associationString, string association, string verb, StringBuilder? output, ref uint length);
}
