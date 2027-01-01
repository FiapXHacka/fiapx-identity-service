namespace FiapX.Identity.Application.Abstractions;

/// <summary>Fixed-window limit shared by every replica (ADR-0010).</summary>
public sealed record FixedWindowPolicy(string Name, int PermitLimit, TimeSpan Window);

public readonly record struct RateLimitDecision(bool Allowed, TimeSpan RetryAfter)
{
    public static RateLimitDecision Allow => new(true, TimeSpan.Zero);
}

public interface IRateLimiter
{
    /// <summary>Counts one request of <paramref name="partition"/>. Fails open when the store is down.</summary>
    Task<RateLimitDecision> AcquireAsync(FixedWindowPolicy policy, string partition, CancellationToken cancellationToken);
}
