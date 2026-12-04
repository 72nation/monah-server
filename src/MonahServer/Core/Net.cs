using System.Net;

namespace MonahServer.Core;

/// <summary>
/// HTTP clients for internet requests (Hugging Face, GitHub, ffmpeg and lexicon downloads, the public URL test).
/// They connect directly unless Network.UseSystemProxy is on: .NET's system-proxy path runs WPAD auto-detection,
/// which on some networks slows downloads to a few KB/s.
/// </summary>
public static class Net
{
    /// <summary>A handler that honors Network.UseSystemProxy. Responses are not decompressed (downloads stay byte-exact).</summary>
    public static SocketsHttpHandler Handler() => new()
    {
        UseProxy = ConfigStore.Current.Network.UseSystemProxy,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(20),
    };

    /// <summary>A new client with the given timeout and the app's User-Agent.</summary>
    public static HttpClient Client(TimeSpan timeout)
    {
        var h = new HttpClient(Handler()) { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"MonahServer/{App.Version}");
        return h;
    }
}
