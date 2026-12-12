using System.Text;

namespace Control_de_viajes.Security;

public sealed record JwtConfiguration(string Issuer, string Audience, string SigningKey, int LifetimeMinutes)
{
    public static JwtConfiguration From(IConfiguration configuration)
    {
        var issuer = configuration["Jwt:Issuer"]?.Trim();
        var audience = configuration["Jwt:Audience"]?.Trim();
        var signingKey = configuration["Jwt:SigningKey"];
        var lifetime = configuration.GetValue("Jwt:LifetimeMinutes", 30);

        if (string.IsNullOrWhiteSpace(issuer)
            || string.IsNullOrWhiteSpace(audience)
            || string.IsNullOrWhiteSpace(signingKey)
            || Encoding.UTF8.GetByteCount(signingKey) < 32
            || lifetime is < 5 or > 60)
        {
            throw new InvalidOperationException(
                "JWT configuration is incomplete. Set Jwt:Issuer, Jwt:Audience, a signing key of at least 32 UTF-8 bytes, and a lifetime from 5 to 60 minutes.");
        }

        return new JwtConfiguration(issuer, audience, signingKey, lifetime);
    }
}
