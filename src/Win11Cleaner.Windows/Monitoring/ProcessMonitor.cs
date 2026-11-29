using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace Win11Cleaner.Windows.Monitoring;

/// <summary>
/// Captures process counters only when requested. Never enables debug privileges or
/// keeps a process handle alive between samples. CPU is a share of the whole machine.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProcessMonitor
{
    private const int MaximumProcesses = 4096;
    private readonly object _gate = new();
    private readonly int _logicalProcessors = NativeMonitoring.GetLogicalProcessorCount();
    private Dictionary<(int Pid, DateTime Started), ProcessSample> _previous = new();

    public DateTimeOffset? MeasuredAt { get; private set; }
    public int SkippedProcesses { get; private set; }
    public bool Truncated { get; private set; }
    public string? Error { get; private set; }

    public IReadOnlyList<ProcessSnapshot> Capture()
    {
        lock (_gate)
        {
            var captured = new List<ProcessSnapshot>();
            var current = new Dictionary<(int Pid, DateTime Started), ProcessSample>();
            SkippedProcesses = 0;
            Truncated = false;
            Error = null;

            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                _previous.Clear();
                MeasuredAt = DateTimeOffset.Now;
                Error = "Die Prozessliste konnte nicht gelesen werden.";
                return captured;
            }

            // Every Process object is disposed, including entries beyond the sample cap.
            for (var index = 0; index < processes.Length; index++)
            {
                using var process = processes[index];
                if (index >= MaximumProcesses)
                {
                    Truncated = true;
                    continue;
                }

                try
                {
                    // PID alone is insufficient: Windows can reuse an exited process ID.
                    var pid = process.Id;
                    var started = process.StartTime.ToUniversalTime();
                    var processorTime = process.TotalProcessorTime;
                    var timestamp = Stopwatch.GetTimestamp();
                    var key = (pid, started);
                    double? cpu = null;
                    if (_previous.TryGetValue(key, out var prior))
                        cpu = CpuUsageCalculator.ProcessPercent(prior.Cpu, processorTime,
                            Stopwatch.GetElapsedTime(prior.Timestamp, timestamp), _logicalProcessors);

                    var snapshot = new ProcessSnapshot(pid, started, process.ProcessName, cpu,
                        Math.Max(0, process.WorkingSet64), CanRequestClose: false);
                    captured.Add(snapshot);
                    current[key] = new ProcessSample(processorTime, timestamp);
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Protected and already exited processes are not treated as zero-load apps.
                    SkippedProcesses++;
                }
            }

            _previous = current;
            MeasuredAt = DateTimeOffset.Now;
            return captured.OrderByDescending(process => process.CpuPercent ?? -1)
                .ThenByDescending(process => process.WorkingSetBytes)
                .ThenBy(process => process.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _previous.Clear();
            MeasuredAt = null;
            SkippedProcesses = 0;
            Truncated = false;
            Error = null;
        }
    }

    private readonly record struct ProcessSample(TimeSpan Cpu, long Timestamp);
}
