using System.Diagnostics;
using System.Text.RegularExpressions;
using MonahServer.Core;

namespace MonahServer.Services.Comfy;

/// <summary>One process-local CUDA selection for a new ComfyUI Desktop session.</summary>
internal static class ComfyGpu
{
    internal static bool CanSelect(string? args) =>
        !Regex.IsMatch(args ?? "", @"--(cpu|directml|cuda-device|default-device|oneapi-device-selector|multi-gpu|disable-cuda)\b|CUDA_VISIBLE_DEVICES", RegexOptions.IgnoreCase)
        && !new[] { "CUDA_VISIBLE_DEVICES", "NVIDIA_VISIBLE_DEVICES", "HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES", "ONEAPI_DEVICE_SELECTOR", "CUDA_DEVICE_ORDER" }
            .Any(key => Environment.GetEnvironmentVariable(key) != null);

    // UUIDs avoid assuming CUDA and nvidia-smi use the same numbering.
    internal static string? Choose(string output, double requiredMiB)
    {
        var devices = new List<(string Uuid, int Free, int Load)>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length != 4 || !f[0].StartsWith("GPU-", StringComparison.Ordinal) || !Guid.TryParseExact(f[0][4..], "D", out _)
                || !int.TryParse(f[1], out int free) || free < 0 || !int.TryParse(f[2], out int load) || load is < 0 or > 100
                || f[3] is not ("Disabled" or "[N/A]")) return null;
            devices.Add((f[0], free, load));
        }
        if (devices.Count < 2 || requiredMiB <= 0) return null;
        return devices.Where(d => d.Free >= requiredMiB).OrderBy(d => d.Load).ThenByDescending(d => d.Free)
            .Select(d => d.Uuid).FirstOrDefault();
    }

    internal static async Task<string?> SelectAsync(string? workflow, CancellationToken ct)
    {
        var resources = ConfigStore.Current.Resources;
        var usage = workflow == null ? null : ResourceManager.Get(workflow, "comfy");
        double need = usage is { Measured: true, FootprintMiB: > 0 } ? usage.FootprintMiB : resources.ComfyJobMiB;
        if (need <= 0) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("nvidia-smi",
                "--query-gpu=uuid,memory.free,utilization.gpu,mig.mode.current --format=csv,noheader,nounits")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            if (p == null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var registration = timeout.Token.Register(() => { try { p.Kill(); } catch { } });
            var output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0 ? Choose(output, need + Math.Max(0, resources.ReserveMiB)) : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            AppLog.Debug("comfy", $"Keeping Desktop GPU defaults ({ex.GetType().Name})");
            return null;
        }
    }
}
