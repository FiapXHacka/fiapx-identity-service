using FiapX.Identity.Application.Users;
using FiapX.Identity.Domain;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FiapX.Identity.Api.Auth;

public sealed class RegisterUserRequest
{
    public string? Name { get; init; }

    public string? Email { get; init; }

    public string? Password { get; init; }
}

public sealed record RegisterUserResponse(Guid Id, string Name, string Email);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/auth");
        auth.MapPost("/register", RegisterAsync).WithName("RegisterUser");
        auth.MapPost("/login", LoginEndpoint.LoginAsync)
            .AddEndpointFilter(LoginRateLimit.FilterAsync)
            .WithName("Login");
        return endpoints;
    }

    internal static async Task<Results<Created<RegisterUserResponse>, ProblemHttpResult>> RegisterAsync(
        RegisterUserRequest request,
        RegisterUserHandler handler,
        CancellationToken cancellationToken)
    {
        var command = new RegisterUserCommand(
            request.Name ?? string.Empty,
            request.Email ?? string.Empty,
            request.Password ?? string.Empty);

        try
        {
            var user = await handler.HandleAsync(command, cancellationToken).ConfigureAwait(false);
            return TypedResults.Created((string?)null, new RegisterUserResponse(user.Id, user.Name, user.Email));
        }
        catch (DomainException ex)
        {
            return TypedResults.Problem(
                title: "Invalid registration",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
        catch (EmailAlreadyRegisteredException ex)
        {
            return TypedResults.Problem(
                title: "E-mail already registered",
                detail: ex.Message,
                statusCode: StatusCodes.Status409Conflict);
        }
    }
}
