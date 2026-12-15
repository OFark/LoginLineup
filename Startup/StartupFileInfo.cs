using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace LoginLineup;

internal static class StartupFileInfo
{
    public static StartupEntry WithFileInfo(StartupEntry entry)
    {
        string? path = entry.Command is null
            ? WindowsStartupService.GetEntryLocation(entry)
            : GetCommandTarget(entry.Command)?.FileName;
        if (!IsLocalFile(path))
        {
            return entry;
        }

        if (string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string? target = ReadShortcutTarget(path!);
            if (!IsLocalFile(target))
            {
                return entry with { FilePath = path };
            }

            path = target;
        }

        return entry with { FilePath = path, Publisher = ReadPublisher(path!) };
    }

    public static void ShowInExplorer(string path)
    {
        Marshal.ThrowExceptionForHR(ParseDisplayName(path, IntPtr.Zero, out IntPtr item, 0, IntPtr.Zero));
        try
        {
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0));
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }

    public static (string FileName, string Arguments)? GetCommandTarget(string command)
    {
        string expanded = Environment.ExpandEnvironmentVariables(command).TrimStart();
        if (expanded.Length == 0)
        {
            return null;
        }

        if (expanded.StartsWith('"'))
        {
            int closingQuote = expanded.IndexOf('"', 1);
            if (closingQuote <= 1)
            {
                return null;
            }

            string fileName = expanded[1..closingQuote];
            return (FindExecutable(fileName) ?? fileName, expanded[(closingQuote + 1)..].TrimStart());
        }

        int firstEnd = -1;
        // For an unquoted path with spaces, Windows tries each possible
        // executable prefix in order before treating the remainder as arguments.
        for (int end = 1; end <= expanded.Length; end++)
        {
            if (end < expanded.Length && !char.IsWhiteSpace(expanded[end]))
            {
                continue;
            }

            if (firstEnd < 0)
            {
                firstEnd = end;
            }

            string? file = FindExecutable(expanded[..end].TrimEnd());
            if (file is not null)
            {
                return (file, expanded[end..].TrimStart());
            }
        }

        // Leave bare executable names to ShellExecute's normal lookup.
        return (expanded[..firstEnd], expanded[firstEnd..].TrimStart());
    }

    private static string? FindExecutable(string name)
    {
        if (name.Length == 0)
        {
            return null;
        }

        if (!Path.IsPathFullyQualified(name))
        {
            if (Path.GetFileName(name) != name)
            {
                return null;
            }

            name = Path.Combine(Environment.SystemDirectory, name);
        }

        if (!Path.HasExtension(name))
        {
            name += ".exe";
        }

        return IsLocalFile(name) ? name : null;
    }

    private static bool IsLocalFile(string? path)
    {
        if (path is null || path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string? root = Path.GetPathRoot(path);
        return root is not null && new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Ram && File.Exists(path);
    }

    private static string? ReadPublisher(string path)
    {
        // These programs launch other code. Their company field describes the
        // launcher, which would misidentify the startup item's publisher.
        string file = Path.GetFileName(path).ToLowerInvariant();
        if (file is "cmd.exe" or "powershell.exe" or "pwsh.exe" or "rundll32.exe" or
            "wscript.exe" or "cscript.exe" or "mshta.exe" or "regsvr32.exe" or "explorer.exe")
        {
            return null;
        }

        try
        {
            return FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ReadShortcutTarget(string path)
    {
        object? shellLink = null;
        try
        {
            shellLink = new ShellLink();
            ((IPersistFile)shellLink).Load(path, 0);
            var target = new StringBuilder(260);
            const uint rawPath = 4;
            return ((IShellLink)shellLink).GetPath(target, target.Capacity, IntPtr.Zero, rawPath) == 0
                ? Environment.ExpandEnvironmentVariables(target.ToString())
                : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            if (shellLink is not null)
            {
                Marshal.ReleaseComObject(shellLink);
            }
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLink
    {
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr findData, uint flags);
    }

    [DllImport("shell32.dll", EntryPoint = "SHParseDisplayName", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ParseDisplayName(
        string name, IntPtr bindContext, out IntPtr item, uint attributesIn, IntPtr attributesOut);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr children, uint flags);
}
