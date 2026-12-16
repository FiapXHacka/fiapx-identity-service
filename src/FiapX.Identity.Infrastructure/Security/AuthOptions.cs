using System.ComponentModel.DataAnnotations;

namespace FiapX.Identity.Infrastructure.Security;

public sealed class AuthOptions : IValidatableObject
{
    public const string SectionName = "Auth";
    public const string DefaultAudience = "fiapx-api";

    public Uri? Issuer { get; set; }

    [Required]
    public string Audience { get; set; } = DefaultAudience;

    public string? SigningKeyPath { get; set; }

    public bool GenerateSigningKey { get; set; }

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(60);

    public string IssuerValue => Issuer?.OriginalString ?? string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Issuer is null)
        {
            yield return new ValidationResult("Auth:Issuer is required.", [nameof(Issuer)]);
        }
        else if (!Issuer.IsAbsoluteUri)
        {
            yield return new ValidationResult("Auth:Issuer must be an absolute URL.", [nameof(Issuer)]);
        }

        if (string.IsNullOrWhiteSpace(SigningKeyPath) && !GenerateSigningKey)
        {
            yield return new ValidationResult(
                "Set Auth:SigningKeyPath to an RSA private key (PEM) or Auth:GenerateSigningKey=true (single replica only).",
                [nameof(SigningKeyPath), nameof(GenerateSigningKey)]);
        }

        if (AccessTokenLifetime <= TimeSpan.Zero)
        {
            yield return new ValidationResult("Auth:AccessTokenLifetime must be positive.", [nameof(AccessTokenLifetime)]);
        }
    }
}
