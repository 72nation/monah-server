using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using MonahServer.Gateway;

namespace MonahServer.Core;

/// <summary>Export and import of the whole setup (.monahbackup zip) and the v1 → v2 migration.</summary>
public static class Backup
{
    public sealed record Options(bool Config = true, bool Users = true, bool Models = true, bool Usage = false, bool Logs = false);

    public static string Create(string zipPath, Options o)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var manifest = new JsonObject { ["app"] = "Monah Server", ["version"] = 2, ["created"] = DateTime.Now.ToString("o"), ["machine"] = Environment.MachineName };
        if (o.Config && File.Exists(Paths.ConfigFile)) zip.CreateEntryFromFile(Paths.ConfigFile, "config/monah.json");
        if (o.Users && File.Exists(Paths.UsersFile)) zip.CreateEntryFromFile(Paths.UsersFile, "config/users.json");
        var ini = ConfigStore.Current.Server.PresetPath;
        if (o.Models && File.Exists(ini)) zip.CreateEntryFromFile(ini, "models.ini");
        if (o.Usage && File.Exists(Paths.DbFile))
        {
            var tmp = Path.Combine(Path.GetTempPath(), "monah-usage-" + Guid.NewGuid().ToString("N") + ".db");
            using (var src = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Paths.DbFile}"))
            {
                src.Open();
                using var cmd = src.CreateCommand();
                cmd.CommandText = $"VACUUM INTO '{tmp.Replace("'", "''")}'";
                cmd.ExecuteNonQuery();
            }
            zip.CreateEntryFromFile(tmp, "data/usage.db");
            File.Delete(tmp);
        }
        if (o.Logs)
            foreach (var f in Directory.GetFiles(Paths.LogDir, "*.log"))
                zip.CreateEntryFromFile(f, "logs/" + Path.GetFileName(f));
        manifest["note"] = "Secrets in monah.json are DPAPI-encrypted for the Windows user that made this backup; on another user or PC re-enter them in Settings.";
        using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write(manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        AppLog.Info("backup", $"Backup written to {zipPath}");
        return zipPath;
    }

    /// <summary>Restores the parts present in the zip. The current files are kept as a safety backup first.</summary>
    public static List<string> Restore(string zipPath)
    {
        var safety = Path.Combine(Paths.BackupDir, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.monahbackup");
        Create(safety, new Options());
        var restored = new List<string>();
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.GetEntry("manifest.json") == null) throw new InvalidDataException("This is not a Monah Server backup.");
        void Extract(string entry, string dest, string label)
        {
            var e = zip.GetEntry(entry);
            if (e == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
            restored.Add(label);
        }
        Extract("config/monah.json", Paths.ConfigFile, "settings");
        Extract("config/users.json", Paths.UsersFile, "API users");
        ConfigStore.Load();
        Extract("models.ini", ConfigStore.Current.Server.PresetPath, "models");
        if (zip.GetEntry("data/usage.db") != null)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Extract("data/usage.db", Paths.DbFile, "usage history");
        }
        UsersStore.Load();
        AppLog.Info("backup", $"Restored {string.Join(", ", restored)} from {zipPath}");
        return restored;
    }

    /// <summary>
    /// v1 kept settings.json in the data folder. Copies its server values into the v2 config once
    /// (the v1 key-file setting is not carried over; v2 keeps API keys as users).
    /// </summary>
    public static void MigrateV1()
    {
        var v1 = Path.Combine(Paths.DataDir, "settings.json");
        if (!File.Exists(v1)) return;
        try
        {
            var n = JsonNode.Parse(File.ReadAllText(v1));
            var c = ConfigStore.Current;
            string? S(string k) => n?[k]?.ToString();
            int? I(string k) => int.TryParse(S(k), out var v) ? v : null;
            if (S("LlamaServerPath") is { Length: > 0 } lp) c.Server.LlamaServerPath = lp;
            if (S("PresetPath") is { Length: > 0 } pp) c.Server.PresetPath = pp;
            if (I("Port") is int port) c.Network.Port = port;
            if (S("Host") is { Length: > 0 } host) c.Network.Host = host;
            if (S("PublicUrl") is { Length: > 0 } pu) c.Network.PublicUrl = pu;
            if (I("ModelsMax") is int mm) c.Server.ModelsMax = mm;
            if (I("IdleUnloadSeconds") is int idle) c.Server.IdleUnloadSeconds = idle;
            if (S("AutoRestart") is { } ar) c.General.AutoRestartServer = ar.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (S("StartServerOnLaunch") is { } ss) c.General.StartServerOnLaunch = ss.Equals("true", StringComparison.OrdinalIgnoreCase);
            ConfigStore.Save();
            File.Move(v1, v1 + ".v1-migrated", true);
            AppLog.Info("app", "Settings from version 1 were moved into config\\monah.json");
        }
        catch (Exception ex) { AppLog.Warn("app", "v1 settings could not be migrated: " + ex.Message); }
    }
}
