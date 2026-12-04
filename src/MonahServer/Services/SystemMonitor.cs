using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using MonahServer.Core;
using MonahServer.Gateway;

namespace MonahServer.Services;

public sealed record GpuInfo(int Index, string Name, double MemUsedMiB, double MemTotalMiB, double Util, double TempC, double PowerW, double PowerLimitW, double FanPct, double ClockMHz)
{
    public double MemFrac => MemTotalMiB > 0 ? MemUsedMiB / MemTotalMiB : 0;
}

/// <summary>A fixed-size time series (one point per sample).</summary>
public sealed class Series
{
    readonly double[] _buf;
    int _start, _count;
    public Series(int capacity) => _buf = new double[capacity];
    public int Capacity => _buf.Length;
    public void Add(double v)
    {
        if (_count < _buf.Length) _buf[(_start + _count++) % _buf.Length] = v;
        else { _buf[_start] = v; _start = (_start + 1) % _buf.Length; }
    }
    public double Last => _count == 0 ? 0 : _buf[(_start + _count - 1) % _buf.Length];
    public double[] ToArray()
    {
        var a = new double[_count];
        for (int i = 0; i < _count; i++) a[i] = _buf[(_start + i) % _buf.Length];
        return a;
    }
    public double Max() => _count == 0 ? 0 : ToArray().Max();
}

/// <summary>
/// Samples CPU, RAM, network, disks, GPUs (persistent nvidia-smi loop) and gateway traffic once a second
/// and keeps history for the live charts.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    readonly Timer _timer;
    Process? _smi;
    readonly object _gpuLock = new();
    List<GpuInfo> _gpus = new();
    long _prevIdle, _prevKernel, _prevUser;
    long _prevRx, _prevTx;
    DateTime _prevNetAt;
    long _tokWindow, _reqWindow, _errWindow;
    DateTime _lastHotWarn = DateTime.MinValue, _lastVramWarn = DateTime.MinValue;

    public int HistoryLength { get; }
    public Series Cpu { get; }
    public Series Ram { get; }
    public Series NetRx { get; }
    public Series NetTx { get; }
    public Series Requests { get; }
    public Series Tokens { get; }
    public Series Errors { get; }
    public Dictionary<int, Series> GpuUtil { get; } = new();
    public Dictionary<int, Series> GpuMem { get; } = new();
    public Dictionary<int, Series> GpuTemp { get; } = new();
    public Dictionary<int, Series> GpuPower { get; } = new();

    public double CpuNow { get; private set; }
    public double RamUsedGB { get; private set; }
    public double RamTotalGB { get; private set; }
    public double NetRxNow { get; private set; }
    public double NetTxNow { get; private set; }
    public IReadOnlyList<GpuInfo> Gpus { get { lock (_gpuLock) return _gpus; } }
    public List<(string Name, double FreeGB, double TotalGB)> Disks { get; private set; } = new();
    public long TotalRequests { get; private set; }
    public long TotalTokens { get; private set; }
    public string CpuName { get; } = CpuModel();
    public int CpuThreads { get; } = Environment.ProcessorCount;

    /// <summary>Raised on a thread-pool thread after each sample.</summary>
    public event Action? Sampled;

    public SystemMonitor()
    {
        var cfg = ConfigStore.Current.Monitoring;
        HistoryLength = Math.Clamp(cfg.HistoryMinutes * 60_000 / Math.Max(250, cfg.SampleIntervalMs), 30, 7200);
        Cpu = new(HistoryLength); Ram = new(HistoryLength); NetRx = new(HistoryLength); NetTx = new(HistoryLength);
        Requests = new(HistoryLength); Tokens = new(HistoryLength); Errors = new(HistoryLength);
        GatewayHost.Request += e =>
        {
            Interlocked.Increment(ref _reqWindow);
            Interlocked.Add(ref _tokWindow, e.Tokens);
            if (e.Status >= 400) Interlocked.Increment(ref _errWindow);
        };
        StartSmi();
        _timer = new Timer(_ => Sample(), null, 500, Math.Max(250, cfg.SampleIntervalMs));
        RefreshDisks();
    }

    void StartSmi()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi",
                $"--query-gpu=index,name,memory.used,memory.total,utilization.gpu,temperature.gpu,power.draw,power.limit,fan.speed,clocks.sm --format=csv,noheader,nounits -lms {Math.Max(500, ConfigStore.Current.Monitoring.SampleIntervalMs)}")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var pending = new List<GpuInfo>();
            int knownGpus = 0;
            p.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                var g = ParseGpu(e.Data);
                if (g == null) return;
                lock (_gpuLock)
                {
                    // nvidia-smi prints one line per GPU per sample, in index order: a lower or equal index starts a new batch.
                    if (pending.Count > 0 && g.Index <= pending[^1].Index) { _gpus = pending; knownGpus = pending.Count; pending = new(); }
                    pending.Add(g);
                    if (knownGpus > 0 && pending.Count == knownGpus) { _gpus = pending; pending = new(); }
                }
            };
            p.Exited += (_, _) => { if (!_disposed) Task.Delay(5000).ContinueWith(_ => { if (!_disposed) StartSmi(); }); };
            p.Start();
            p.BeginOutputReadLine();
            _smi = p;
        }
        catch (Exception ex) { AppLog.Warn("monitor", "nvidia-smi is not available: " + ex.Message); }
    }

    static GpuInfo? ParseGpu(string line)
    {
        var f = line.Split(',').Select(s => s.Trim()).ToArray();
        if (f.Length < 10) return null;
        double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return int.TryParse(f[0], out var idx) ? new GpuInfo(idx, f[1].Replace("NVIDIA GeForce ", ""), D(f[2]), D(f[3]), D(f[4]), D(f[5]), D(f[6]), D(f[7]), D(f[8]), D(f[9])) : null;
    }

    bool _disposed;

    void Sample()
    {
        try
        {
            // CPU
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                long di = idle - _prevIdle, dk = kernel - _prevKernel, du = user - _prevUser;
                if (_prevKernel != 0 && dk + du > 0) CpuNow = Math.Clamp(100.0 * (dk + du - di) / (dk + du), 0, 100);
                _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
            }
            Cpu.Add(CpuNow);

            // RAM
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms))
            {
                RamTotalGB = ms.ullTotalPhys / 1073741824.0;
                RamUsedGB = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
            }
            Ram.Add(RamTotalGB > 0 ? 100 * RamUsedGB / RamTotalGB : 0);

            // Network (all up, non-loopback adapters)
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try { var s = ni.GetIPStatistics(); rx += s.BytesReceived; tx += s.BytesSent; } catch { }
            }
            var now = DateTime.UtcNow;
            if (_prevNetAt != default)
            {
                var dt = Math.Max(0.1, (now - _prevNetAt).TotalSeconds);
                NetRxNow = Math.Max(0, (rx - _prevRx) / dt);
                NetTxNow = Math.Max(0, (tx - _prevTx) / dt);
            }
            _prevRx = rx; _prevTx = tx; _prevNetAt = now;
            NetRx.Add(NetRxNow); NetTx.Add(NetTxNow);

            // GPUs
            var hw = ConfigStore.Current.Hardware;
            foreach (var g in Gpus)
            {
                Get(GpuUtil, g.Index).Add(g.Util);
                Get(GpuMem, g.Index).Add(100 * g.MemFrac);
                Get(GpuTemp, g.Index).Add(g.TempC);
                Get(GpuPower, g.Index).Add(g.PowerW);
                if (g.TempC >= hw.GpuTempWarnC && (DateTime.Now - _lastHotWarn).TotalMinutes > 10)
                {
                    _lastHotWarn = DateTime.Now;
                    Notifier.Event("gpu.hot", "GPU is hot", $"{g.Name} reached {g.TempC:0} °C");
                }
                if (100 * g.MemFrac >= hw.VramWarnPercent && (DateTime.Now - _lastVramWarn).TotalMinutes > 30)
                {
                    _lastVramWarn = DateTime.Now;
                    Notifier.Event("vram.full", "VRAM almost full", $"{g.Name}: {g.MemUsedMiB / 1024:0.0} of {g.MemTotalMiB / 1024:0.0} GB in use");
                }
            }

            // Gateway traffic
            long r = Interlocked.Exchange(ref _reqWindow, 0), t = Interlocked.Exchange(ref _tokWindow, 0), e = Interlocked.Exchange(ref _errWindow, 0);
            Requests.Add(r); Tokens.Add(t); Errors.Add(e);
            TotalRequests += r; TotalTokens += t;

            if (DateTime.Now.Second % 30 == 0) RefreshDisks();
            Sampled?.Invoke();
        }
        catch (Exception ex) { AppLog.Debug("monitor", ex.Message); }
    }

    Series Get(Dictionary<int, Series> d, int i)
    {
        lock (d)
        {
            if (!d.TryGetValue(i, out var s)) d[i] = s = new Series(HistoryLength);
            return s;
        }
    }

    void RefreshDisks()
    {
        try
        {
            Disks = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                .Select(d => (d.Name.TrimEnd('\\'), d.AvailableFreeSpace / 1073741824.0, d.TotalSize / 1073741824.0)).ToList();
        }
        catch { }
    }

    static string CpuModel()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (k?.GetValue("ProcessorNameString") as string)?.Trim() ?? "CPU";
        }
        catch { return "CPU"; }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        try { if (_smi is { HasExited: false }) _smi.Kill(); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
