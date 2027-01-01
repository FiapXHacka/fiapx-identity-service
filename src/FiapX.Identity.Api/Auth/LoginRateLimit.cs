using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FiapX.Identity.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace FiapX.Identity.Api.Auth;

/// <summary><c>RateLimiting:Login</c>: attempts per client IP and e-mail (ADR-0010: 5 per minute).</summary>
public sealed class LoginRateLimitOptions
{
    public const string SectionName = "RateLimiting:Login";

    public int PermitLimit { get; set; } = 5;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Brute-force protection of <c>POST /auth/login</c>: a fixed window in Redis per client IP and e-mail, counting every
/// attempt (right or wrong) before the password is checked. Over the limit the answer is <c>429</c> with
/// <c>Retry-After</c>, even for the right password. Redis down: the login goes on (fail open, logged and counted).
/// </summary>
public static class LoginRateLimit
{
    internal const string PolicyName = "login";

    public static IServiceCollection AddLoginRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LoginRateLimitOptions>()
            .Bind(configuration.GetSection(LoginRateLimitOptions.SectionName))
            .Validate(o => o.PermitLimit > 0 && o.Window >= TimeSpan.FromSeconds(1), "Invalid RateLimiting:Login.")
            .ValidateOnStart();
        return services;
    }

    internal static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var request = context.Arguments.OfType<LoginRequest>().FirstOrDefault();
        var limits = http.RequestServices.GetRequiredService<IOptions<LoginRateLimitOptions>>().Value;
        var limiter = http.RequestServices.GetRequiredService<IRateLimiter>();

        var decision = await limiter.AcquireAsync(
                new FixedWindowPolicy(PolicyName, limits.PermitLimit, limits.Window),
                Partition(http.Connection.RemoteIpAddress, request?.Email),
                http.RequestAborted)
            .ConfigureAwait(false);
        if (decision.Allowed)
        {
            return await next(context).ConfigureAwait(false);
        }

        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(decision.RetryAfter.TotalSeconds))
            .ToString(CultureInfo.InvariantCulture);
        return TypedResults.Problem(
            title: "Too many login attempts",
            detail: $"Limit of {limits.PermitLimit} login attempts per {limits.Window.TotalMinutes:0.##} min. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    /// <summary>
    /// SHA-256 of the client IP and the e-mail as the login compares it (trimmed, case-insensitive), so the Redis keys
    /// carry no e-mail addresses. Behind the gateway the IP is the one it appended to <c>X-Forwarded-For</c>
    /// (<c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>); without it every client would share the proxy's address.
    /// </summary>
    internal static string Partition(IPAddress? clientIp, string? email)
    {
        var ip = clientIp is null ? "unknown" : (clientIp.IsIPv4MappedToIPv6 ? clientIp.MapToIPv4() : clientIp).ToString();
        var normalizedEmail = (email ?? string.Empty).Trim().ToUpperInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{ip}\n{normalizedEmail}")));
    }
}
