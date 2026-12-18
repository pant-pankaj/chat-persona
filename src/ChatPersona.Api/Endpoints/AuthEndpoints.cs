using System.Net.Mail;
using System.Security.Claims;
using ChatPersona.Api.Storage;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace ChatPersona.Api.Endpoints;

public sealed record Credentials(string Email, string Password);
public sealed record RefreshRequest(string RefreshToken);

public static class AuthEndpoints
{
    public const int MinPasswordLength = 8;

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth").RequireRateLimiting("auth").WithTags("Auth");

        // Returns { tokenType, accessToken, expiresIn, refreshToken } on success.
        auth.MapPost("/register", async (Credentials body, IChatStore store, IPasswordHasher<UserRecord> hasher) =>
        {
            var email = body.Email?.Trim() ?? "";
            if (!IsEmail(email))
                return Http.Problem(400, "invalid_email", "Enter a valid email address.");
            if ((body.Password ?? "").Length < MinPasswordLength)
                return Http.Problem(400, "weak_password", $"Use a password of at least {MinPasswordLength} characters.");

            var user = new UserRecord { Id = Http.NewId(), Email = email.ToLowerInvariant(), PasswordHash = "" };
            user.PasswordHash = hasher.HashPassword(user, body.Password!);

            if (!await store.TryCreateUserAsync(user))
                return Http.Problem(409, "email_taken", "An account with this email already exists.");

            return SignIn(user);
        });

        auth.MapPost("/login", async (Credentials body, IChatStore store, IPasswordHasher<UserRecord> hasher) =>
        {
            var user = await store.FindUserByEmailAsync(body.Email?.Trim() ?? "");
            if (user is null || hasher.VerifyHashedPassword(user, user.PasswordHash, body.Password ?? "") == PasswordVerificationResult.Failed)
                return Http.Problem(401, "invalid_login", "Email or password is incorrect.");
            return SignIn(user);
        });

        auth.MapPost("/refresh", async (RefreshRequest body, IOptionsMonitor<BearerTokenOptions> options, IChatStore store) =>
        {
            var protector = options.Get(BearerTokenDefaults.AuthenticationScheme).RefreshTokenProtector;
            var ticket = protector.Unprotect(body.RefreshToken);
            if (ticket?.Properties.ExpiresUtc is not { } expires || DateTimeOffset.UtcNow >= expires)
                return Http.Problem(401, "refresh_expired", "Please log in again.");

            var userId = ticket.Principal.FindFirstValue(ClaimTypes.NameIdentifier);
            var user = userId is null ? null : await store.GetUserAsync(userId);
            if (user is null)
                return Http.Problem(401, "refresh_expired", "Please log in again.");

            return SignIn(user);
        });
    }

    private static IResult SignIn(UserRecord user)
    {
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Email, user.Email),
        }, BearerTokenDefaults.AuthenticationScheme);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
    }

    private static bool IsEmail(string email) =>
        email.Length <= 254 && MailAddress.TryCreate(email, out var addr) && addr.Address == email && email.Contains('.');
}
