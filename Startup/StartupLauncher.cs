using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.CSharp.RuntimeBinder;

namespace LoginLineup;

internal static class StartupLauncher
{
    public static int? Open(string fileName, string arguments)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            OpenThroughDesktop(fileName, arguments);
            return null;
        }

        var startInfo = new ProcessStartInfo(fileName)
        {
            Arguments = arguments,
            UseShellExecute = true
        };

        if (Path.IsPathFullyQualified(fileName) &&
            string.Equals(Path.GetExtension(fileName), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.UseShellExecute = false;
            try
            {
                using Process? executable = Process.Start(startInfo);
                return executable?.Id;
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 740)
            {
                // An executable that requests elevation needs the shell's UAC prompt.
                startInfo.UseShellExecute = true;
            }
        }

        using Process? process = Process.Start(startInfo);
        return process?.Id;
    }

    private static void OpenThroughDesktop(string fileName, string arguments)
    {
        // LoginLineup may be elevated to manage machine-wide settings. Ask the
        // signed-in user's desktop to launch the item using its normal token.
        var shellWindowsType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!;
        try
        {
            dynamic shellWindows = Activator.CreateInstance(shellWindowsType)!;
            object location = 0;
            object? root = null;
            const int desktopWindow = 8;
            const int needDispatch = 1;
            dynamic? desktop = shellWindows.FindWindowSW(ref location, ref root, desktopWindow, out int _, needDispatch);
            if (desktop is null)
            {
                throw new InvalidOperationException("The Windows desktop is unavailable. Reopen LoginLineup without administrator rights to run this item.");
            }

            desktop.Document.Application.ShellExecute(fileName, arguments, "", "open", 1);
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException)
        {
            throw new InvalidOperationException("The Windows desktop couldn’t launch this item. Reopen LoginLineup without administrator rights and try again.", error);
        }
    }
}
