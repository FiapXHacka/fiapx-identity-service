using FiapX.Identity.Application.Users;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FiapX.Identity.Api.Auth;

public sealed class LoginRequest
{
    public string? Email { get; init; }

    public string? Password { get; init; }
}

public sealed record LoginResponse(string AccessToken, int ExpiresIn);

public static class LoginEndpoint
{
    internal static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> LoginAsync(
        LoginRequest request,
        LoginHandler handler,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return TypedResults.Problem(
                title: "Invalid login",
                detail: "E-mail and password are required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var token = await handler.HandleAsync(new LoginCommand(request.Email, request.Password), cancellationToken)
                .ConfigureAwait(false);
            return TypedResults.Ok(new LoginResponse(token.AccessToken, token.ExpiresIn));
        }
        catch (InvalidCredentialsException ex)
        {
            return TypedResults.Problem(
                title: "Invalid credentials",
                detail: ex.Message,
                statusCode: StatusCodes.Status401Unauthorized);
        }
    }
}
