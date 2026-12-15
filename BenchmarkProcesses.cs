using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LoginLineup;

internal static partial class StartupListActions
{
    internal readonly record struct BenchmarkUsage(long? PrivateRamBytes, double? CpuSeconds, int? Threads);

    internal sealed class BenchmarkProcesses(StartupApp app)
    {
        private readonly (string? FilePath, string? AppId) identity = GetProcessIdentity(app);
        private readonly HashSet<int> baseline = TakeSnapshot().Select(process => process.Id).ToHashSet();
        private readonly Dictionary<int, (long StartedAt, long CpuTicks)> observed = new();
        private readonly long launchTime = DateTime.UtcNow.ToFileTimeUtc();
        private readonly int session = GetCurrentSession();
        private readonly StringBuilder path = new(32768);
        private readonly StringBuilder appId = new(256);

        public bool HasSeenProcess => observed.Count > 0;

        public BenchmarkUsage Read(int? launchedPid)
        {
            var snapshot = TakeSnapshot();
            var children = snapshot.ToLookup(process => process.Parent);
            var candidates = new Queue<(ProcessEntry Entry, long? ParentStarted)>(snapshot
                .Where(process => !baseline.Contains(process.Id) &&
                    (process.Id == launchedPid || observed.ContainsKey(process.Id) || IsDirectCandidate(process)))
                .Select(process => (process, (long?)null)));
            if (launchedPid is int launcher && !snapshot.Any(process => process.Id == launcher))
            {
                foreach (var child in children[launcher])
                {
                    candidates.Enqueue((child, launchTime));
                }
            }

            var visited = new HashSet<int>();
            long ram = 0;
            int threads = 0;
            bool anyLive = false;
            bool ramAvailable = true;
            while (candidates.TryDequeue(out var candidate))
            {
                var (item, parentStarted) = candidate;
                if (visited.Contains(item.Id) || baseline.Contains(item.Id) ||
                    !ProcessIdToSessionId(item.Id, out int itemSession) || itemSession != session)
                {
                    continue;
                }

                using var handle = OpenProcess(QueryLimitedInformation, false, item.Id);
                if (handle.IsInvalid || !GetProcessTimes(handle, out long started, out long exited, out long kernel, out long user) ||
                    started < launchTime || exited != 0)
                {
                    continue;
                }

                bool matched = item.Id == launchedPid || observed.TryGetValue(item.Id, out var previous) && previous.StartedAt == started ||
                    MatchIdentity(handle) || parentStarted is long parent && parent <= started;
                if (!matched)
                {
                    continue;
                }

                visited.Add(item.Id);
                observed[item.Id] = (started, kernel + user);
                foreach (var child in children[item.Id])
                {
                    candidates.Enqueue((child, started));
                }

                threads += item.Threads;
                anyLive = true;
                var memory = new ExtendedMemoryCounters { Size = (uint)Marshal.SizeOf<ExtendedMemoryCounters>() };
                if (GetProcessMemoryInfo(handle, ref memory, memory.Size))
                {
                    ram += (long)memory.PrivateWorkingSet;
                }
                else
                {
                    ramAvailable = false;
                }
            }

            return new BenchmarkUsage(anyLive && ramAvailable ? ram : null,
                HasSeenProcess ? observed.Values.Sum(item => item.CpuTicks) / (double)TimeSpan.TicksPerSecond : null,
                anyLive ? threads : null);
        }

        private bool IsDirectCandidate(ProcessEntry process) => identity.AppId is not null ||
            identity.FilePath is not null && string.Equals(Path.GetFileName(identity.FilePath), process.Executable, StringComparison.OrdinalIgnoreCase);

        private bool MatchIdentity(SafeProcessHandle handle)
        {
            uint size = (uint)appId.Capacity;
            if (identity.AppId is not null && GetApplicationUserModelId(handle, ref size, appId) == 0)
            {
                return identity.AppId.Equals(appId.ToString(), StringComparison.OrdinalIgnoreCase);
            }

            int length = path.Capacity;
            return identity.FilePath is not null && QueryFullProcessImageName(handle, 0, path, ref length) &&
                identity.FilePath.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        private static int GetCurrentSession()
        {
            using var process = Process.GetCurrentProcess();
            return process.SessionId;
        }
    }

    private static List<ProcessEntry> TakeSnapshot()
    {
        using var handle = CreateToolhelp32Snapshot(0x00000002, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        var processes = new List<ProcessEntry>();
        if (!handle.IsInvalid && Process32First(handle, ref entry))
        {
            do
            {
                processes.Add(entry);
            } while (Process32Next(handle, ref entry));
        }

        return processes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public int Id;
        public nuint DefaultHeap;
        public uint ModuleId;
        public int Threads;
        public int Parent;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedMemoryCounters
    {
        public uint Size;
        public uint PageFaults;
        public nuint PeakWorkingSet;
        public nuint WorkingSet;
        public nuint PeakPagedPool;
        public nuint PagedPool;
        public nuint PeakNonPagedPool;
        public nuint NonPagedPool;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(int process, out int session);

    [DllImport("psapi.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(SafeProcessHandle process, ref ExtendedMemoryCounters counters, uint size);
}
