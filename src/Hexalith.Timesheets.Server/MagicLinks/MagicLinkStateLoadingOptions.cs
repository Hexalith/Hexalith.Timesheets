namespace Hexalith.Timesheets.Server.MagicLinks;

/// <summary>Bounds the invocation deadline and total authoritative history read costs.</summary>
public sealed class MagicLinkStateLoadingOptions
{
    /// <summary>The default maximum number of raw history pages.</summary>
    internal const int DefaultMaxPages = 64;

    /// <summary>The default maximum number of raw history events.</summary>
    internal const int DefaultMaxEvents = 10_000;

    /// <summary>The default maximum number of raw history payload bytes.</summary>
    internal const long DefaultMaxPayloadBytes = 16 * 1024 * 1024;

    /// <summary>Gets or sets the total stream page allowance, including repeated stream reads.</summary>
    public int MaxPages { get; set; } = DefaultMaxPages;

    /// <summary>Gets or sets the total raw event allowance, before normalization.</summary>
    public int MaxEvents { get; set; } = DefaultMaxEvents;

    /// <summary>Gets or sets the total raw payload byte allowance.</summary>
    public long MaxPayloadBytes { get; set; } = DefaultMaxPayloadBytes;

    /// <summary>Gets or sets the total elapsed allowance shared by candidate, history and catalog reads.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Checks that all allowances are positive and within supported hard limits.</summary>
    public bool IsValid()
        => MaxPages is > 0 and <= 256
            && MaxEvents is > 0 and <= 100_000
            && MaxPayloadBytes is > 0 and <= 128 * 1024 * 1024
            && Timeout > TimeSpan.Zero && Timeout <= TimeSpan.FromSeconds(30);
}
