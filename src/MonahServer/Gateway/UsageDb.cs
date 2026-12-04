using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using MonahServer.Core;

namespace MonahServer.Gateway;

public sealed record UsageRecord(
    DateTime Time, string UserId, string UserName, string Model, string Endpoint, string Method, int Status,
    long PromptTokens, long CompletionTokens, long DurationMs, long TtftMs, bool Stream, string ClientIp, string UserAgent, string? Error);

public sealed record UserSummary(string UserId, string UserName, long Requests, long PromptTokens, long CompletionTokens, long Errors, double AvgMs, DateTime? Last);
public sealed record Bucket(DateTime Start, long Requests, long PromptTokens, long CompletionTokens, long Errors, double AvgMs);
public sealed record Slice(string Key, long Requests, long Tokens);

/// <summary>SQLite store of every gateway request (data\usage.db). Writes are queued off the request path.</summary>
public static class UsageDb
{
    static string Cs => new SqliteConnectionStringBuilder { DataSource = Paths.DbFile, Cache = SqliteCacheMode.Shared }.ToString();
    static readonly Channel<UsageRecord> Queue = Channel.CreateUnbounded<UsageRecord>();
    static readonly Dictionary<string, long> MonthTokens = new();
    static string _month = "";

    public static event Action<UsageRecord>? Recorded;

    public static void Init()
    {
        Paths.Ensure();
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS requests(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts INTEGER NOT NULL, user_id TEXT, user_name TEXT, model TEXT,
              endpoint TEXT, method TEXT, status INTEGER, prompt_tokens INTEGER, completion_tokens INTEGER,
              duration_ms INTEGER, ttft_ms INTEGER, stream INTEGER, client_ip TEXT, user_agent TEXT, error TEXT);
            CREATE INDEX IF NOT EXISTS ix_req_ts ON requests(ts);
            CREATE INDEX IF NOT EXISTS ix_req_user ON requests(user_id, ts);
            """);
        LoadMonthTotals();
        _ = Task.Run(WriterLoop);
    }

    static SqliteConnection Open() { var c = new SqliteConnection(Cs); c.Open(); return c; }

    static void Exec(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }

    static long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
    static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    public static void Add(UsageRecord r)
    {
        lock (MonthTokens)
        {
            var m = DateTime.Now.ToString("yyyyMM");
            if (m != _month) { MonthTokens.Clear(); _month = m; }
            MonthTokens[r.UserId] = MonthTokens.GetValueOrDefault(r.UserId) + r.PromptTokens + r.CompletionTokens;
        }
        Queue.Writer.TryWrite(r);
        try { Recorded?.Invoke(r); } catch { }
    }

    public static long TokensThisMonth(string userId) { lock (MonthTokens) return MonthTokens.GetValueOrDefault(userId); }

    static void LoadMonthTotals()
    {
        var start = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT user_id, SUM(prompt_tokens+completion_tokens) FROM requests WHERE ts >= $s GROUP BY user_id";
        cmd.Parameters.AddWithValue("$s", Ms(start));
        using var r = cmd.ExecuteReader();
        lock (MonthTokens)
        {
            _month = DateTime.Now.ToString("yyyyMM");
            while (r.Read()) MonthTokens[r.IsDBNull(0) ? "" : r.GetString(0)] = r.IsDBNull(1) ? 0 : r.GetInt64(1);
        }
    }

    static async Task WriterLoop()
    {
        var batch = new List<UsageRecord>();
        while (await Queue.Reader.WaitToReadAsync())
        {
            while (Queue.Reader.TryRead(out var r)) batch.Add(r);
            try
            {
                using var c = Open();
                using var tx = c.BeginTransaction();
                foreach (var r in batch)
                {
                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO requests(ts,user_id,user_name,model,endpoint,method,status,prompt_tokens,completion_tokens,duration_ms,ttft_ms,stream,client_ip,user_agent,error)
                        VALUES($ts,$u,$un,$m,$e,$me,$s,$p,$c,$d,$t,$st,$ip,$ua,$err)
                        """;
                    cmd.Parameters.AddWithValue("$ts", Ms(r.Time));
                    cmd.Parameters.AddWithValue("$u", r.UserId);
                    cmd.Parameters.AddWithValue("$un", r.UserName);
                    cmd.Parameters.AddWithValue("$m", r.Model);
                    cmd.Parameters.AddWithValue("$e", r.Endpoint);
                    cmd.Parameters.AddWithValue("$me", r.Method);
                    cmd.Parameters.AddWithValue("$s", r.Status);
                    cmd.Parameters.AddWithValue("$p", r.PromptTokens);
                    cmd.Parameters.AddWithValue("$c", r.CompletionTokens);
                    cmd.Parameters.AddWithValue("$d", r.DurationMs);
                    cmd.Parameters.AddWithValue("$t", r.TtftMs);
                    cmd.Parameters.AddWithValue("$st", r.Stream ? 1 : 0);
                    cmd.Parameters.AddWithValue("$ip", r.ClientIp);
                    cmd.Parameters.AddWithValue("$ua", r.UserAgent);
                    cmd.Parameters.AddWithValue("$err", (object?)r.Error ?? DBNull.Value);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex) { AppLog.Error("usage", "Could not write usage: " + ex.Message); }
            batch.Clear();
        }
    }

    static (string where, List<SqliteParameter> ps) Filter(DateTime from, DateTime to, string? userId)
    {
        var ps = new List<SqliteParameter> { new("$f", Ms(from)), new("$t", Ms(to)) };
        var w = "ts >= $f AND ts < $t";
        if (!string.IsNullOrEmpty(userId)) { w += " AND user_id = $u"; ps.Add(new("$u", userId)); }
        return (w, ps);
    }

    public static List<UserSummary> Summaries(DateTime from, DateTime to)
    {
        var list = new List<UserSummary>();
        var (w, ps) = Filter(from, to, null);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT user_id, MAX(user_name), COUNT(*), SUM(prompt_tokens), SUM(completion_tokens), SUM(CASE WHEN status>=400 THEN 1 ELSE 0 END), AVG(duration_ms), MAX(ts) FROM requests WHERE {w} GROUP BY user_id ORDER BY 3 DESC";
        cmd.Parameters.AddRange(ps);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new UserSummary(S(r, 0), S(r, 1), L(r, 2), L(r, 3), L(r, 4), L(r, 5), r.IsDBNull(6) ? 0 : r.GetDouble(6), r.IsDBNull(7) ? null : FromMs(r.GetInt64(7))));
        return list;
    }

    /// <summary>Time buckets (bucketMinutes wide) between from and to, zero-filled.</summary>
    public static List<Bucket> Series(DateTime from, DateTime to, int bucketMinutes, string? userId = null)
    {
        var (w, ps) = Filter(from, to, userId);
        long size = bucketMinutes * 60_000L;
        long f0 = Ms(from);
        var map = new Dictionary<long, Bucket>();
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"SELECT (ts - $f) / {size}, COUNT(*), SUM(prompt_tokens), SUM(completion_tokens), SUM(CASE WHEN status>=400 THEN 1 ELSE 0 END), AVG(duration_ms) FROM requests WHERE {w} GROUP BY 1";
            cmd.Parameters.AddRange(ps);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long i = r.GetInt64(0);
                map[i] = new Bucket(FromMs(f0 + i * size), L(r, 1), L(r, 2), L(r, 3), L(r, 4), r.IsDBNull(5) ? 0 : r.GetDouble(5));
            }
        }
        var list = new List<Bucket>();
        long n = Math.Max(1, (Ms(to) - f0 + size - 1) / size);
        for (long i = 0; i < n; i++) list.Add(map.TryGetValue(i, out var b) ? b : new Bucket(FromMs(f0 + i * size), 0, 0, 0, 0, 0));
        return list;
    }

    public static List<Slice> ByModel(DateTime from, DateTime to, string? userId = null) => Group("model", from, to, userId);
    public static List<Slice> ByEndpoint(DateTime from, DateTime to, string? userId = null) => Group("endpoint", from, to, userId);

    static List<Slice> Group(string col, DateTime from, DateTime to, string? userId)
    {
        var (w, ps) = Filter(from, to, userId);
        var list = new List<Slice>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT IFNULL({col},''), COUNT(*), SUM(prompt_tokens+completion_tokens) FROM requests WHERE {w} GROUP BY 1 ORDER BY 3 DESC, 2 DESC";
        cmd.Parameters.AddRange(ps);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new Slice(S(r, 0), L(r, 1), L(r, 2)));
        return list;
    }

    public static List<UsageRecord> Recent(DateTime from, DateTime to, string? userId = null, int limit = 500)
    {
        var (w, ps) = Filter(from, to, userId);
        var list = new List<UsageRecord>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT ts,user_id,user_name,model,endpoint,method,status,prompt_tokens,completion_tokens,duration_ms,ttft_ms,stream,client_ip,user_agent,error FROM requests WHERE {w} ORDER BY ts DESC LIMIT {limit}";
        cmd.Parameters.AddRange(ps);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new UsageRecord(FromMs(r.GetInt64(0)), S(r, 1), S(r, 2), S(r, 3), S(r, 4), S(r, 5), (int)L(r, 6), L(r, 7), L(r, 8), L(r, 9), L(r, 10), L(r, 11) == 1, S(r, 12), S(r, 13), r.IsDBNull(14) ? null : r.GetString(14)));
        return list;
    }

    public static string ExportCsv(DateTime from, DateTime to, string? userId = null)
    {
        var sb = new StringBuilder("time,user_id,user,model,endpoint,method,status,prompt_tokens,completion_tokens,duration_ms,ttft_ms,stream,client_ip,user_agent,error\n");
        foreach (var r in Recent(from, to, userId, int.MaxValue).AsEnumerable().Reverse())
            sb.AppendLine(string.Join(',', new[]
            {
                r.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), r.UserId, r.UserName, r.Model, r.Endpoint, r.Method,
                r.Status.ToString(), r.PromptTokens.ToString(), r.CompletionTokens.ToString(), r.DurationMs.ToString(), r.TtftMs.ToString(),
                r.Stream ? "1" : "0", r.ClientIp, r.UserAgent, r.Error ?? "",
            }.Select(Csv)));
        return sb.ToString();
    }

    public static string ExportJson(DateTime from, DateTime to, string? userId = null) =>
        JsonSerializer.Serialize(Recent(from, to, userId, int.MaxValue).AsEnumerable().Reverse(), ConfigStore.Json);

    static string Csv(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public static int Prune(int keepDays)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM requests WHERE ts < $t";
        cmd.Parameters.AddWithValue("$t", Ms(DateTime.Now.AddDays(-keepDays)));
        return cmd.ExecuteNonQuery();
    }

    public static void DeleteUser(string userId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM requests WHERE user_id = $u";
        cmd.Parameters.AddWithValue("$u", userId);
        cmd.ExecuteNonQuery();
    }

    public static (long rows, long bytes) Stats()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM requests";
        long rows = (long)(cmd.ExecuteScalar() ?? 0L);
        long bytes = File.Exists(Paths.DbFile) ? new FileInfo(Paths.DbFile).Length : 0;
        return (rows, bytes);
    }

    static string S(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? "";
    static long L(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
}
