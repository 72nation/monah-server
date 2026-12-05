using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MonahServer.Core;

/// <summary>
/// Windows RedirectionGuard: a process with it enforced cannot follow junctions and symbolic links created by
/// non-admin users, and every child process inherits it. Installers such as Inno Setup enable it on themselves, so an
/// app the installer starts after an update gets it too: llama-server then fails on the symbolic links of the
/// Hugging Face cache and Windows notifications stop working.
/// </summary>
public static class RedirectionGuard
{
    const int ProcessRedirectionTrustPolicy = 16;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessMitigationPolicy(IntPtr process, int policy, out uint buffer, UIntPtr length);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    /// <summary>True when RedirectionGuard is enforced on this process.</summary>
    public static bool IsEnforced()
    {
        try { return GetProcessMitigationPolicy(GetCurrentProcess(), ProcessRedirectionTrustPolicy, out var flags, (UIntPtr)4) && (flags & 1) != 0; }
        catch { return false; }
    }

    static string StampFile => Path.Combine(Paths.DataDir, "data", "relaunch.stamp");

    /// <summary>
    /// When RedirectionGuard is enforced, starts this app again through Explorer (which does not pass the guard on)
    /// and returns true: the caller exits. Returns false when the guard is off, or when a relaunch was already tried
    /// in the last two minutes, so a PC that enforces the guard everywhere cannot loop.
    /// </summary>
    public static bool RelaunchWithoutGuard()
    {
        if (!IsEnforced()) return false;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            if (File.Exists(StampFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(StampFile) < TimeSpan.FromMinutes(2)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(StampFile)!);
            File.WriteAllText(StampFile, DateTime.UtcNow.ToString("O"));
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, $"\"{exe}\"") { UseShellExecute = false });
            return true;
        }
        catch { return false; }
    }
}
