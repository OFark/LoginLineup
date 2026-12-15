using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LoginLineup;

internal static class SystemCalm
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RollingDuration = TimeSpan.FromSeconds(1);

    internal readonly record struct Sample(TimeSpan Elapsed, TimeSpan CalmFor, string Status);

    internal sealed class CalmWindow(CalmSettings settings)
    {
        private readonly Queue<(double CpuUse, bool RamAvailable, TimeSpan Duration)> window = new();
        private TimeSpan calmFor;
        private double MaximumCpuUse => settings.CpuThresholdPercent / 100.0;

        public TimeSpan Add(double? cpuUse, bool ramAvailable, TimeSpan interval)
        {
            if (cpuUse is not (>= 0 and <= 1))
            {
                window.Clear();
                return calmFor = TimeSpan.Zero;
            }

            window.Enqueue((cpuUse.Value, ramAvailable, interval));
            while (window.Count > 4)
            {
                window.Dequeue();
            }

            double milliseconds = window.Sum(item => item.Duration.TotalMilliseconds);
            double busyMilliseconds = window.Sum(item => item.CpuUse * item.Duration.TotalMilliseconds);
            calmFor = window.Count == 4 && cpuUse < MaximumCpuUse && window.All(item => item.RamAvailable) &&
                milliseconds > 0 && busyMilliseconds / milliseconds < MaximumCpuUse
                ? (calmFor == TimeSpan.Zero ? RollingDuration : calmFor + interval)
                : TimeSpan.Zero;
            return calmFor;
        }
    }

    internal sealed class Sampler(CalmSettings settings)
    {
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly CalmWindow window = new(settings);
        private (ulong Total, ulong Idle)? previous = ReadCpuTimes();
        private TimeSpan previousSample;

        public TimeSpan Elapsed => elapsed.Elapsed;

        public async Task<Sample> NextAsync(CancellationToken token, TimeSpan? deadline = null)
        {
            TimeSpan delay = SampleInterval - (Elapsed - previousSample);
            if (deadline is { } limit && limit - Elapsed < delay)
            {
                delay = limit - Elapsed;
            }

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay((int)Math.Ceiling(delay.TotalMilliseconds), token);
            }

            token.ThrowIfCancellationRequested();
            var current = ReadCpuTimes();
            TimeSpan now = Elapsed;
            double? cpuUse = null;
            if (previous is { } start && current is { } end && end.Total > start.Total && end.Idle >= start.Idle)
            {
                cpuUse = 1 - (double)(end.Idle - start.Idle) / (end.Total - start.Total);
            }

            previous = current;
            ulong requiredMemory = (ulong)settings.MinimumMemoryMb * 1024 * 1024;
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            bool memoryRead = requiredMemory == 0 || GlobalMemoryStatusEx(ref memory);
            bool memoryAvailable = memory.AvailablePhysical >= requiredMemory;
            TimeSpan calmFor = window.Add(cpuUse, memoryRead && memoryAvailable, now - previousSample);
            previousSample = now;
            string status = !memoryRead || cpuUse is null ? "Waiting for system readings" :
                !memoryAvailable ? "Waiting for available memory" : ProgressText(calmFor, settings);
            return new Sample(now, calmFor, status);
        }
    }

    public static async Task<bool> WaitAsync(string appName, CalmSettings settings, Action<string>? report = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var requiredCalm = TimeSpan.FromMilliseconds(settings.CpuWaitMs);
        var maximumWait = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        var sampler = new Sampler(settings);
        report?.Invoke(ProgressText(TimeSpan.Zero, settings));

        while (sampler.Elapsed < maximumWait)
        {
            var sample = await sampler.NextAsync(cancellationToken, maximumWait);
            if (sample.CalmFor >= requiredCalm)
            {
                return true;
            }

            report?.Invoke(sample.Status);
        }

        Trace.TraceInformation($"Wait for Calm timed out after {sampler.Elapsed.TotalSeconds:F1} seconds for {appName}.");
        return false;
    }

    internal static string ProgressText(TimeSpan calmFor, CalmSettings settings) =>
        $"Waiting for calm · {(int)calmFor.TotalMilliseconds:N0} / {settings.CpuWaitMs:N0} ms";

    private static (ulong Total, ulong Idle)? ReadCpuTimes() =>
        GetSystemTimes(out ulong idle, out ulong kernel, out ulong user) ? (kernel + user, idle) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
