using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace PersonalAcounting.Api.Security;

public class JwtSettings
{
    public string Key { get; set; } = "";
    public string Issuer { get; set; } = "personal-acounting-api";
    public string Audience { get; set; } = "personal-acounting";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;

    public SymmetricSecurityKey SigningKey()
    {
        var bytes = Encoding.UTF8.GetBytes(Key);
        if (bytes.Length < 32)
            throw new InvalidOperationException("Jwt:Key debe tener al menos 32 bytes.");
        return new SymmetricSecurityKey(bytes);
    }
}
