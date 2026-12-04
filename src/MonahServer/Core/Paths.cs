using System.Security.Cryptography;
using System.Text;

namespace MonahServer.Core;

/// <summary>Where Monah Server keeps its data (%USERPROFILE%\MonahServer).</summary>
public static class Paths
{
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "MonahServer");
    public static string ConfigDir => Path.Combine(DataDir, "config");
    public static string ConfigFile => Path.Combine(ConfigDir, "monah.json");
    public static string UsersFile => Path.Combine(ConfigDir, "users.json");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string DbFile => Path.Combine(DataDir, "data", "usage.db");
    public static string BackupDir => Path.Combine(DataDir, "backups");
    public static string AgentsDir => Path.Combine(DataDir, "agents");
    public static string WorkflowsDir => Path.Combine(DataDir, "workflows");

    public static void Ensure()
    {
        foreach (var d in new[] { DataDir, ConfigDir, LogDir, Path.GetDirectoryName(DbFile)!, BackupDir, AgentsDir, WorkflowsDir })
            Directory.CreateDirectory(d);
    }
}

/// <summary>DPAPI (current user) protection for secrets stored in the config file.</summary>
public static class Secrets
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MonahServer.v2");

    public static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string b64)
    {
        if (string.IsNullOrEmpty(b64)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    public static string Sha256(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    /// <summary>New API key: "msk-" + 40 url-safe random chars (240 bits).</summary>
    public static string NewApiKey()
    {
        const string abc = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var bytes = RandomNumberGenerator.GetBytes(40);
        var sb = new StringBuilder("msk-");
        foreach (var b in bytes) sb.Append(abc[b % abc.Length]);
        return sb.ToString();
    }

    public static string NewInternalKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
}
