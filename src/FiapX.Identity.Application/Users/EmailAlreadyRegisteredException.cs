namespace FiapX.Identity.Application.Users;

public sealed class EmailAlreadyRegisteredException : Exception
{
    public EmailAlreadyRegisteredException() : base("E-mail is already registered.")
    {
    }

    public EmailAlreadyRegisteredException(string message) : base(message)
    {
    }

    public EmailAlreadyRegisteredException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
