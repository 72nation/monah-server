using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;

namespace MonahServer.Services;

/// <summary>A display adapter.</summary>
public sealed record GpuAdapter(string Name, string Vendor, double VramMiB);

/// <summary>What this PC has, for choosing builds and showing in Help → System.</summary>
public sealed record HardwareInfo(List<GpuAdapter> Gpus, string? NvidiaDriver, string CpuName, int Threads, double RamGB, bool Avx2)
{
    /// <summary>CUDA 13 builds need driver 580 or newer.</summary>
    public bool DriverTooOldForCuda13 => NvidiaDriver != null && double.TryParse(NvidiaDriver.Split('.')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var major) && major < 580;

    /// <summary>The llama.cpp Windows build that fits: cuda-13.5 (NVIDIA, driver 580+), cuda-12.4 (older NVIDIA driver), vulkan (AMD, Intel) or cpu.</summary>
    public string RecommendedLlamaVariant =>
        Gpus.Any(g => g.Vendor == "nvidia") && NvidiaDriver != null ? (DriverTooOldForCuda13 ? "cuda-12.4" : "cuda-13.5") :
        Gpus.Any(g => g.Vendor is "amd" or "intel" && g.VramMiB >= 2048) ? "vulkan" : "cpu";
}

/// <summary>Hardware detection without extra dependencies: display adapters from the registry, NVIDIA details from nvidia-smi.</summary>
public static class Hardware
{
    static HardwareInfo? _cached;
    static DateTime _at;

    /// <summary>Detects GPUs, the NVIDIA driver, CPU and RAM (cached for 10 minutes).</summary>
    public static async Task<HardwareInfo> DetectAsync()
    {
        if (_cached != null && DateTime.UtcNow - _at < TimeSpan.FromMinutes(10)) return _cached;
        var gpus = new List<GpuAdapter>();
        string? driver = null;
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=name,memory.total,driver_version --format=csv,noheader,nounits")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            var text = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var c = line.Split(',').Select(x => x.Trim()).ToArray();
                if (c.Length < 3) continue;
                double.TryParse(c[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var mem);
                gpus.Add(new GpuAdapter(c[0], "nvidia", mem));
                driver = c[2];
            }
        }
        catch { }
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in cls?.GetSubKeyNames().Where(n => n.All(char.IsDigit)) ?? Enumerable.Empty<string>())
            {
                using var k = cls!.OpenSubKey(sub);
                var name = k?.GetValue("DriverDesc") as string;
                if (string.IsNullOrEmpty(name) || gpus.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                var vendor = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "nvidia" :
                             name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "amd" :
                             name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "intel" : "other";
                if (vendor == "nvidia" && gpus.Any(g => g.Vendor == "nvidia")) continue;
                if (vendor == "other" && (name.Contains("Basic", StringComparison.OrdinalIgnoreCase) || name.Contains("Remote", StringComparison.OrdinalIgnoreCase) || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))) continue;
                double mem = k?.GetValue("HardwareInformation.qwMemorySize") is long q ? q / 1048576.0 : k?.GetValue("HardwareInformation.qwMemorySize") is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0) / 1048576.0 : 0;
                gpus.Add(new GpuAdapter(name, vendor, mem));
            }
        }
        catch { }
        var mon = App.Current?.Monitor;
        _cached = new HardwareInfo(gpus, driver, mon?.CpuName ?? Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "", Environment.ProcessorCount,
            // the monitor knows RAM only after its first sample; the GC's view of physical memory is the fallback
            mon?.RamTotalGB is > 0 ? mon.RamTotalGB : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0, System.Runtime.Intrinsics.X86.Avx2.IsSupported);
        _at = DateTime.UtcNow;
        return _cached;
    }
}
