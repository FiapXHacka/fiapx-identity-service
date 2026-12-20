namespace FiapX.Identity.Application.Users;

public sealed class InvalidCredentialsException : Exception
{
    public InvalidCredentialsException() : base("E-mail or password is incorrect.")
    {
    }

    public InvalidCredentialsException(string message) : base(message)
    {
    }

    public InvalidCredentialsException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
