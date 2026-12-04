using System.Diagnostics;
using Microsoft.Win32;

namespace MonahServer.Services;

/// <summary>Start-with-Windows (per-user Run key, starts minimized to the tray) and the firewall rule.</summary>
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "MonahServer";

    static string ExePath => Environment.ProcessPath!;

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string s && s.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, $"\"{ExePath}\" --tray");
        else k.DeleteValue(ValueName, false);
    }

    public const string FirewallRuleName = "Monah Server";
    const string LegacyRuleName = "Monah Server (llama-server)";

    /// <summary>
    /// Allows inbound TCP on the gateway port for MonahServer.exe (LAN only unless lanOnly is false)
    /// and removes the v1 rule for llama-server. Shows one UAC prompt.
    /// </summary>
    public static bool ApplyFirewallRule(int port, bool lanOnly)
    {
        try
        {
            var remote = lanOnly ? "remoteip=localsubnet " : "";
            var cmd = $"netsh advfirewall firewall delete rule name=\"{LegacyRuleName}\" & " +
                      $"netsh advfirewall firewall delete rule name=\"{FirewallRuleName}\" & " +
                      $"netsh advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow protocol=TCP " +
                      $"localport={port} program=\"{ExePath}\" {remote}profile=any";
            var psi = new ProcessStartInfo("cmd.exe", $"/c {cmd}") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var p = Process.Start(psi);
            p?.WaitForExit(20000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    public static bool FirewallRuleExists()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{FirewallRuleName}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode == 0 && o.Contains(FirewallRuleName);
        }
        catch { return false; }
    }
}
