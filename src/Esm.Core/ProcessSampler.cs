using System.Diagnostics;

namespace Esm.Core;

/// <summary>One measurement of a single process. Cpu is null on the first sample of a process (needs two points).</summary>
public readonly record struct ResourceSample(int Pid, double? CpuPercent, long WorkingSetBytes);

/// <summary>
/// CPU and RAM of one process only (the server), not of the whole PC.
/// CPU is normalised to all logical cores like the Task Manager: 100 % = the whole machine busy.
/// </summary>
public sealed class ProcessSampler : IDisposable
{
    Process? _proc;
    int _pid = -1;
    TimeSpan _lastCpu;
    long _lastStamp;

    /// <summary>Highest values since the current process was first sampled.</summary>
    public double PeakCpuPercent { get; private set; }
    public long PeakWorkingSetBytes { get; private set; }

    /// <summary>Physical memory of this PC.</summary>
    public static long TotalMemoryBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    public static int LogicalCores => Environment.ProcessorCount;

    public ResourceSample? Sample(int? pid)
    {
        if (pid is not { } id)
        {
            Reset();
            return null;
        }
        try
        {
            if (id != _pid || _proc is null)
            {
                Reset();
                _proc = Process.GetProcessById(id);
                _pid = id;
                _lastCpu = _proc.TotalProcessorTime;
                _lastStamp = Stopwatch.GetTimestamp();
                var ws0 = _proc.WorkingSet64;
                PeakWorkingSetBytes = ws0;
                return new ResourceSample(id, null, ws0);
            }

            _proc.Refresh();
            if (_proc.HasExited)
            {
                Reset();
                return null;
            }
            var cpu = _proc.TotalProcessorTime;
            var now = Stopwatch.GetTimestamp();
            var wall = Stopwatch.GetElapsedTime(_lastStamp, now).TotalMilliseconds;
            double? pct = wall > 0 ? Math.Clamp((cpu - _lastCpu).TotalMilliseconds / (wall * LogicalCores) * 100.0, 0, 100) : null;
            _lastCpu = cpu;
            _lastStamp = now;
            var ws = _proc.WorkingSet64;
            if (pct is { } p && p > PeakCpuPercent) PeakCpuPercent = p;
            if (ws > PeakWorkingSetBytes) PeakWorkingSetBytes = ws;
            return new ResourceSample(id, pct, ws);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // the process ended between two samples
            Reset();
            return null;
        }
    }

    void Reset()
    {
        _proc?.Dispose();
        _proc = null;
        _pid = -1;
        PeakCpuPercent = 0;
        PeakWorkingSetBytes = 0;
    }

    public void Dispose() => Reset();
}
