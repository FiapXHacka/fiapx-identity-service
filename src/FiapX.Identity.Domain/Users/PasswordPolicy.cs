namespace FiapX.Identity.Domain.Users;

public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public static void EnsureValid(string? password)
    {
        if (password is null || password.Length is < MinLength or > MaxLength)
        {
            throw new DomainException($"Password must have between {MinLength} and {MaxLength} characters.");
        }
    }
}
