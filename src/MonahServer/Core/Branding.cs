namespace MonahServer.Core;

/// <summary>Developer, company and support details shown on the Help page, in the installer and in update requests.</summary>
public static class Branding
{
    /// <summary>Product name.</summary>
    public const string Product = "Monah Server";
    /// <summary>Developer.</summary>
    public const string Developer = "Andre Ross";
    /// <summary>Company that publishes the app.</summary>
    public const string Company = "72Nation LLC";
    /// <summary>Company tagline.</summary>
    public const string Tagline = "One system · One network · One world";
    /// <summary>Company website.</summary>
    public const string Website = "https://72nation.com";
    /// <summary>The 72Nation organization on GitHub.</summary>
    public const string GitHub = "https://github.com/72nation";
    /// <summary>Source code repository (also the app update channel by default).</summary>
    public const string Repository = "https://github.com/72nation/monah-server";
    /// <summary>Developer's Hugging Face profile.</summary>
    public const string HuggingFace = "https://huggingface.co/ross-dev";
    /// <summary>Support email address.</summary>
    public const string SupportEmail = "ross@72nation.com";
    /// <summary>User-Agent for update checks.</summary>
    public static string UserAgent => $"MonahServer/{App.Version} (+{Website})";
}
