using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using MonahServer.Core;

namespace MonahServer.Services;

/// <summary>
/// Files produced by generation endpoints when the client asks for response_format "url".
/// Each file gets a random 128-bit name and is served without an API key (like OpenAI's signed links) at
/// /v1/generated/{name} until Integrations.Files.TtlMinutes passes; expired files are deleted.
/// </summary>
public static class GeneratedFiles
{
    /// <summary>Folder that holds the files.</summary>
    public static string Dir => Path.Combine(Paths.DataDir, "generated");

    /// <summary>The URL path prefix.</summary>
    public const string Prefix = "/v1/generated/";

    static DateTime _lastPrune = DateTime.MinValue;

    /// <summary>Stores a file and returns its absolute URL, based on the request's address unless Files.BaseUrl is set.</summary>
    public static string Save(HttpContext ctx, byte[] data, string ext)
    {
        Directory.CreateDirectory(Dir);
        Prune();
        var name = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + (ext.StartsWith('.') ? ext : "." + ext);
        File.WriteAllBytes(Path.Combine(Dir, name), data);
        return BaseUrl(ctx) + Prefix + name;
    }

    static string BaseUrl(HttpContext ctx)
    {
        var cfg = ConfigStore.Current.Integrations.Files.BaseUrl.TrimEnd('/');
        if (cfg.Length > 0) return cfg.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? cfg[..^3] : cfg;
        var h = ctx.Request.Headers;
        var proto = ConfigStore.Current.Network.TrustForwardedHeaders && h["X-Forwarded-Proto"].Count > 0 ? h["X-Forwarded-Proto"].ToString() : ctx.Request.Scheme;
        var host = ConfigStore.Current.Network.TrustForwardedHeaders && h["X-Forwarded-Host"].Count > 0 ? h["X-Forwarded-Host"].ToString() : ctx.Request.Host.Value;
        return $"{proto}://{host}";
    }

    /// <summary>Serves GET /v1/generated/{name}. Returns false when the path is not a generated file.</summary>
    public static async Task<bool> TryServeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value ?? "";
        if (!path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var name = path[Prefix.Length..];
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9a-f]{32}\.[a-z0-9]{1,5}$"))
        {
            ctx.Response.StatusCode = 404;
            return true;
        }
        var file = Path.Combine(Dir, name);
        if (!File.Exists(file) || Expired(file))
        {
            ctx.Response.StatusCode = 404;
            return true;
        }
        ctx.Response.ContentType = Comfy.ComfyService.KindOf(name).mime switch
        {
            "application/octet-stream" => Path.GetExtension(name) switch { ".mp3" => "audio/mpeg", ".wav" => "audio/wav", _ => "application/octet-stream" },
            var m => m,
        };
        ctx.Response.Headers.CacheControl = "private, max-age=3600";
        await ctx.Response.SendFileAsync(file, ctx.RequestAborted);
        return true;
    }

    static bool Expired(string file) => File.GetCreationTimeUtc(file) < DateTime.UtcNow.AddMinutes(-Math.Max(1, ConfigStore.Current.Integrations.Files.TtlMinutes));

    /// <summary>Deletes expired files (at most every 5 minutes).</summary>
    public static void Prune()
    {
        if ((DateTime.UtcNow - _lastPrune).TotalMinutes < 5) return;
        _lastPrune = DateTime.UtcNow;
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir)) if (Expired(f)) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    /// <summary>Number of files and their total size.</summary>
    public static (int count, long bytes) Stats()
    {
        try
        {
            if (!Directory.Exists(Dir)) return (0, 0);
            var f = Directory.GetFiles(Dir);
            return (f.Length, f.Sum(x => new FileInfo(x).Length));
        }
        catch { return (0, 0); }
    }
}
