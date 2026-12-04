using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MonahServer.Core;

namespace MonahServer.Gateway;

public enum UserRole { Admin, User }

/// <summary>An API user. The key itself is never stored, only its SHA-256 hash and a short prefix for display.</summary>
public sealed class ApiUser
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>person, agent or service (for grouping and icons).</summary>
    public string Kind { get; set; } = "person";
    public UserRole Role { get; set; } = UserRole.User;
    public string KeyHash { get; set; } = "";
    public string KeyPreview { get; set; } = "";
    public bool CustomKey { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public string? LastIp { get; set; }
    /// <summary>Model ids this user may call. Empty = all models.</summary>
    public List<string> AllowedModels { get; set; } = new();
    public int RateLimitPerMinute { get; set; }
    public int MaxConcurrent { get; set; }
    public long MonthlyTokenQuota { get; set; }
    public string Color { get; set; } = "#6366F1";
    public string Notes { get; set; } = "";

    public bool IsAdmin => Role == UserRole.Admin;
    public bool Expired => ExpiresAt is DateTime e && e < DateTime.Now;
    public bool CanUseModel(string? model) =>
        string.IsNullOrEmpty(model) || AllowedModels.Count == 0 || AllowedModels.Any(m => m.Equals(model, StringComparison.OrdinalIgnoreCase));

    public static string Preview(string key) => key.Length <= 10 ? "••••" : $"{key[..Math.Min(8, key.Length)]}…{key[^4..]}";
}

/// <summary>users.json: the API users and their hashed keys.</summary>
public static class UsersStore
{
    static readonly object Lock = new();
    static List<ApiUser> _users = new();
    static Dictionary<string, ApiUser> _byHash = new();
    public static event Action? Changed;

    public static IReadOnlyList<ApiUser> All { get { lock (Lock) return _users.ToList(); } }

    public static void Load()
    {
        lock (Lock)
        {
            try
            {
                _users = File.Exists(Paths.UsersFile)
                    ? JsonSerializer.Deserialize<List<ApiUser>>(File.ReadAllText(Paths.UsersFile), ConfigStore.Json) ?? new()
                    : new();
            }
            catch (Exception ex)
            {
                AppLog.Error("users", "users.json could not be read: " + ex.Message);
                _users = new();
            }
            Reindex();
        }
    }

    static void Reindex() => _byHash = _users.Where(u => u.KeyHash.Length > 0).GroupBy(u => u.KeyHash).ToDictionary(g => g.Key, g => g.First());

    public static void Save()
    {
        lock (Lock)
        {
            Paths.Ensure();
            var tmp = Paths.UsersFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_users, ConfigStore.Json));
            File.Move(tmp, Paths.UsersFile, true);
            Reindex();
        }
        Changed?.Invoke();
    }

    /// <summary>Finds the user for a presented key (hash lookup, then constant-time compare).</summary>
    public static ApiUser? Authenticate(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var h = Secrets.Sha256(key.Trim());
        ApiUser? u;
        lock (Lock) _byHash.TryGetValue(h, out u);
        if (u == null) return null;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(h), Encoding.ASCII.GetBytes(u.KeyHash)) ? u : null;
    }

    /// <summary>Creates a user with a generated key; returns the key (shown once).</summary>
    public static string Create(ApiUser user)
    {
        var key = Secrets.NewApiKey();
        SetKey(user, key, custom: false);
        lock (Lock) _users.Add(user);
        Save();
        AppLog.Info("users", $"API user created: {user.Name} ({user.Role})");
        return key;
    }

    /// <summary>Adds a user with a key the admin typed in (custom key).</summary>
    public static void CreateWithCustomKey(ApiUser user, string key)
    {
        if (key.Trim().Length < 16) throw new ArgumentException("A custom key needs at least 16 characters.");
        if (Authenticate(key) != null) throw new ArgumentException("This key is already in use by another user.");
        SetKey(user, key.Trim(), custom: true);
        lock (Lock) _users.Add(user);
        Save();
        AppLog.Warn("users", $"API user with a custom key created: {user.Name} ({user.Role})");
    }

    public static string Rotate(ApiUser user)
    {
        var key = Secrets.NewApiKey();
        SetKey(user, key, custom: false);
        Save();
        AppLog.Info("users", $"Key rotated for {user.Name}");
        return key;
    }

    static void SetKey(ApiUser u, string key, bool custom)
    {
        u.KeyHash = Secrets.Sha256(key);
        u.KeyPreview = ApiUser.Preview(key);
        u.CustomKey = custom;
    }

    public static void Update(ApiUser user)
    {
        lock (Lock)
        {
            int i = _users.FindIndex(x => x.Id == user.Id);
            if (i >= 0) _users[i] = user; else _users.Add(user);
        }
        Save();
    }

    public static void Delete(string id)
    {
        lock (Lock) _users.RemoveAll(u => u.Id == id);
        Save();
    }

    public static ApiUser? Get(string id) { lock (Lock) return _users.FirstOrDefault(u => u.Id == id); }

    public static void Touch(ApiUser u, string? ip)
    {
        u.LastUsedAt = DateTime.Now;
        u.LastIp = ip;
    }

    /// <summary>Saves LastUsed info periodically (not on every request).</summary>
    public static void FlushTouches() { try { Save(); } catch { } }
}
