using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Security;

namespace PersonalAcounting.Api.Endpoints;

public record RegisterRequest(
    [property: Required, EmailAddress, StringLength(255)] string Email,
    [property: Required, StringLength(128, MinimumLength = 10)] string Password,
    [property: Required, StringLength(100)] string Name);

public record LoginRequest(
    [property: Required, StringLength(255)] string Email,
    [property: Required, StringLength(128)] string Password);

public record RefreshRequest([property: Required, StringLength(100)] string RefreshToken);

public record UserResponse(Guid Id, string Email, string Name, DateTime CreatedAt);

public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    // Se verifica cuando el email no existe, para que la respuesta tarde lo mismo.
    private static string? _dummyHash;

    public static void MapAuth(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/auth").WithTags("Auth");
        var anonymous = group.MapGroup("").AllowAnonymous().RequireRateLimiting(RateLimitPolicy);
        anonymous.MapPost("/register", Register);
        anonymous.MapPost("/login", Login);
        anonymous.MapPost("/refresh", Refresh);
        anonymous.MapPost("/logout", Logout);
        group.MapGet("/me", Me);
    }

    private static async Task<IResult> Register(
        RegisterRequest request, AppDbContext db, IPasswordHasher<AppUser> hasher, TokenService tokens, CancellationToken ct)
    {
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            Email = Normalize(request.Email),
            Name = request.Name.Trim(),
            PasswordHash = "",
            CreatedAt = DateTime.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, request.Password);

        // Si la sesión no se puede crear, tampoco queda guardado el usuario.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.AppUsers.Add(user);
        await db.SaveChangesAsync(ct);
        var session = await tokens.StartSessionAsync(user.Id, ct);
        await transaction.CommitAsync(ct);
        return Results.Json(session, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Login(
        LoginRequest request, AppDbContext db, IPasswordHasher<AppUser> hasher, TokenService tokens, CancellationToken ct)
    {
        var email = Normalize(request.Email);
        var user = await db.AppUsers.SingleOrDefaultAsync(u => u.Email == email, ct);
        var hash = user?.PasswordHash ?? (_dummyHash ??= hasher.HashPassword(null!, Guid.NewGuid().ToString()));
        var result = hasher.VerifyHashedPassword(user!, hash, request.Password);
        if (user is null || result == PasswordVerificationResult.Failed)
            return Results.Problem("Email o contraseña incorrectos.", statusCode: StatusCodes.Status401Unauthorized);

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, request.Password);
        return Results.Ok(await tokens.StartSessionAsync(user.Id, ct));
    }

    private static async Task<IResult> Refresh(RefreshRequest request, TokenService tokens, CancellationToken ct) =>
        await tokens.RefreshAsync(request.RefreshToken, ct) is { } response
            ? Results.Ok(response)
            : Results.Problem("La sesión no es válida o caducó.", statusCode: StatusCodes.Status401Unauthorized);

    private static async Task<IResult> Logout(RefreshRequest request, TokenService tokens, CancellationToken ct)
    {
        await tokens.EndSessionAsync(request.RefreshToken, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Me(ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var user = await db.AppUsers.Where(u => u.Id == userId)
            .Select(u => new UserResponse(u.Id, u.Email, u.Name, u.CreatedAt)).SingleOrDefaultAsync(ct);
        return user is null ? Results.NotFound() : Results.Ok(user);
    }

    private static string Normalize(string email) => email.Trim().ToLowerInvariant();
}
