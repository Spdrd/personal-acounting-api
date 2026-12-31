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
    /// pudo ser robado y se revoca la sesión completa. La excepción es que su reemplazo siga sin usar:
    /// la respuesta se perdió (por ejemplo, se cerró la app) y se entrega otro. Devuelve null si no es válido.
    /// </summary>
    public async Task<TokenResponse?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // El bloqueo pone en fila las peticiones simultáneas con el mismo token.
        var stored = await db.RefreshTokens
            .FromSql($"SELECT * FROM refresh_tokens WHERE token_hash = {hash} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (stored is null)
            return null;

        var now = DateTime.UtcNow;
        TokenResponse? response = null;
        if (stored.RevokedAt is null)
        {
            if (stored.ExpiresAt <= now)
                return null;
            await db.RefreshTokens.Where(t => t.Id == stored.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            response = await IssueAsync(stored.UserId, stored.FamilyId, ct);
        }
        else if (stored.ExpiresAt > now && await ReplaceUnusedAsync(stored, now, ct))
        {
            logger.LogInformation("Se reemplaza un refresh token no recibido en la sesión {FamilyId}", stored.FamilyId);
            response = await IssueAsync(stored.UserId, stored.FamilyId, ct);
        }
        else
        {
            logger.LogWarning("Refresh token reutilizado; se revoca la sesión {FamilyId}", stored.FamilyId);
            await RevokeFamilyAsync(stored.FamilyId, ct);
        }

        await transaction.CommitAsync(ct);
        return response;
    }

    /// <summary>
    /// Anula el reemplazo de un token usado, si nadie lo usó. Al anularlo también se caduca, para
    /// distinguirlo de uno usado: si después aparece, dos equipos comparten la sesión y se revoca.
    /// </summary>
    private async Task<bool> ReplaceUnusedAsync(RefreshToken used, DateTime now, CancellationToken ct)
    {
        var laterUsed = await db.RefreshTokens.AnyAsync(t => t.FamilyId == used.FamilyId
            && t.CreatedAt > used.CreatedAt && t.RevokedAt != null && t.ExpiresAt > t.RevokedAt, ct);
        return !laterUsed && await db.RefreshTokens
            .Where(t => t.FamilyId == used.FamilyId && t.RevokedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.ExpiresAt, now), ct) == 1;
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
