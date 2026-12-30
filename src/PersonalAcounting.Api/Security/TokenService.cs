using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PersonalAcounting.Api.Data;

namespace PersonalAcounting.Api.Security;

public record TokenResponse(string AccessToken, DateTime AccessTokenExpiresAt, string RefreshToken, DateTime RefreshTokenExpiresAt);

public class TokenService(AppDbContext db, JwtSettings settings, ILogger<TokenService> logger)
{
    /// <summary>Abre una sesión nueva.</summary>
    public Task<TokenResponse> StartSessionAsync(Guid userId, CancellationToken ct) =>
        IssueAsync(userId, Guid.CreateVersion7(), ct);

    /// <summary>
    /// Cambia un refresh token por otro. Cada token sirve una sola vez: si llega uno ya usado,
    /// pudo ser robado y se revoca la sesión completa. Devuelve null si no es válido.
    /// </summary>
    public async Task<TokenResponse?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null || stored.ExpiresAt <= DateTime.UtcNow)
            return null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Actualización atómica: si llegan dos peticiones con el mismo token, solo una lo consume.
        var consumed = await db.RefreshTokens
            .Where(t => t.Id == stored.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow), ct);

        TokenResponse? response = null;
        if (consumed == 1)
            response = await IssueAsync(stored.UserId, stored.FamilyId, ct);
        else
        {
            logger.LogWarning("Refresh token reutilizado; se revoca la sesión {FamilyId}", stored.FamilyId);
            await RevokeFamilyAsync(stored.FamilyId, ct);
        }

        await transaction.CommitAsync(ct);
        return response;
    }

    public async Task EndSessionAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is not null)
            await RevokeFamilyAsync(stored.FamilyId, ct);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow), ct);

    private async Task<TokenResponse> IssueAsync(Guid userId, Guid familyId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var refreshToken = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var stored = new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = Hash(refreshToken),
            CreatedAt = now,
            ExpiresAt = now.AddDays(settings.RefreshTokenDays)
        };
        db.RefreshTokens.Add(stored);
        await db.SaveChangesAsync(ct);

        var expires = now.AddMinutes(settings.AccessTokenMinutes);
        var accessToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, userId.ToString())]),
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(settings.SigningKey(), SecurityAlgorithms.HmacSha256)
        });
        return new TokenResponse(accessToken, expires, refreshToken, stored.ExpiresAt);
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public static class UserExtensions
{
    /// <summary>Id del usuario autenticado. Siempre sale del token, nunca de la petición.</summary>
    public static Guid Id(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(JwtRegisteredClaimNames.Sub)!);
}
