using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Win11Cleaner.Core.Monitoring;

namespace Win11Cleaner.Windows.Monitoring;

/// <summary>
/// On-demand local counters. Owns no timer, service, process or persistent native handle.
/// The first CPU sample is deliberately unknown until a second sample is available.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SystemMonitor
{
    private readonly object _gate = new();
    private (DateTimeOffset At, ulong Idle, ulong Kernel, ulong User)? _previous;
    private readonly int _processorCount = NativeMonitoring.GetLogicalProcessorCount();

    public SystemSnapshot Capture()
    {
        lock (_gate)
        {
            var errors = new List<string>(3);
            double? cpu = null;
            CpuObservation? observation = null;
            // GetSystemTimes is limited to one processor group above 64 processors.
            // Do not present a partial group's load as the entire machine's load.
            if (_processorCount > 64)
            {
                errors.Add("CPU-Gesamtlast bei mehr als 64 logischen Prozessoren nicht verfügbar.");
                _previous = null;
            }
            else if (NativeMonitoring.GetSystemTimes(out var idle, out var kernel, out var user))
            {
                var observedAt = DateTimeOffset.UtcNow;
                if (_previous is { } previous)
                    observation = CpuUsageCalculator.SystemObservation(previous.At, observedAt,
                        previous.Idle, previous.Kernel,
                        previous.User, idle.Ticks, kernel.Ticks, user.Ticks);
                if (observation is not null) cpu = (double)observation.BusyTicks / observation.TotalTicks * 100;
                _previous = (observedAt, idle.Ticks, kernel.Ticks, user.Ticks);
            }
            else
            {
                errors.Add($"CPU-Messung nicht verfügbar (Windows-Fehler {Marshal.GetLastWin32Error()}).");
                _previous = null;
            }

            var memory = new NativeMonitoring.MemoryStatus
            {
                Length = (uint)Marshal.SizeOf<NativeMonitoring.MemoryStatus>()
            };
            ulong totalMemory = 0;
            ulong availableMemory = 0;
            if (NativeMonitoring.GlobalMemoryStatusEx(ref memory) &&
                memory.TotalPhysical > 0 && memory.AvailablePhysical <= memory.TotalPhysical)
            {
                totalMemory = memory.TotalPhysical;
                availableMemory = memory.AvailablePhysical;
            }
            else
            {
                errors.Add($"Arbeitsspeicher-Messung nicht verfügbar (Windows-Fehler {Marshal.GetLastWin32Error()}).");
            }

            long? diskTotal = null;
            long? diskFree = null;
            var diskName = "Systemlaufwerk";
            try
            {
                var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
                if (string.IsNullOrWhiteSpace(systemRoot))
                    throw new IOException("Das Systemlaufwerk konnte nicht ermittelt werden.");
                var disk = new DriveInfo(systemRoot);
                diskName = disk.Name;
                if (disk.IsReady && disk.DriveType == DriveType.Fixed)
                {
                    diskTotal = disk.TotalSize;
                    diskFree = disk.AvailableFreeSpace;
                }
                else
                {
                    errors.Add("Speicherplatz des Systemlaufwerks nicht verfügbar.");
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add("Speicherplatz des Systemlaufwerks konnte nicht gelesen werden.");
            }

            return new SystemSnapshot(DateTimeOffset.Now, cpu, totalMemory, availableMemory,
                diskTotal, diskFree, diskName, errors.Count == 0 ? null : string.Join(" ", errors))
            { CpuObservation = observation };
        }
    }

    /// <summary>Discard old deltas when monitoring resumes after being paused or minimized.</summary>
    public void Reset()
    {
        lock (_gate)
            _previous = null;
    }
}
