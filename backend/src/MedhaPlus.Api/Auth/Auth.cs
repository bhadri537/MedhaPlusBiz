using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace MedhaPlus.Api.Auth;

public static class Policies
{
    /// <summary>Any authenticated user or API key (Viewer and above).</summary>
    public const string Read = "read";
    /// <summary>Admin or Operator: create, import, send.</summary>
    public const string Write = "write";
    public const string Admin = "admin";
}

public static class AuthSchemes
{
    public const string Smart = "smart";
    public const string ApiKey = "ApiKey";
    public const string ApiKeyHeader = "X-Api-Key";
}

public static class ClaimsExtensions
{
    public static string Actor(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue(ClaimTypes.Name) ?? "unknown";

    public static string Source(this ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == AuthSchemes.ApiKey ? "api" : "ui";
}

public class TokenService(IOptions<JwtOptions> options)
{
    private readonly JwtOptions _opt = options.Value;

    public (string token, DateTime expires) Create(AppUser user)
    {
        var expires = DateTime.UtcNow.AddMinutes(_opt.ExpiryMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(ClaimTypes.Role, user.Role),
        };
        var creds = new SigningCredentials(SigningKey(_opt), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(_opt.Issuer, _opt.Audience, claims, expires: expires, signingCredentials: creds);
        return (new JwtSecurityTokenHandler().WriteToken(jwt), expires);
    }

    public static SymmetricSecurityKey SigningKey(JwtOptions opt)
    {
        if (string.IsNullOrWhiteSpace(opt.SigningKey) || opt.SigningKey.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be configured with at least 32 characters.");
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(opt.SigningKey));
    }
}

/// <summary>Authenticates external applications with the X-Api-Key header.</summary>
public class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiKeyService keys) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(AuthSchemes.ApiKeyHeader, out var values) || string.IsNullOrWhiteSpace(values))
            return AuthenticateResult.NoResult();
        var key = await keys.ValidateAsync(values.ToString().Trim(), Context.RequestAborted);
        if (key is null) return AuthenticateResult.Fail("Invalid or revoked API key.");
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, key.Id.ToString()),
            new Claim(ClaimTypes.Name, $"api-key:{key.Name}"),
            new Claim(ClaimTypes.Role, key.Role),
            new Claim("api_key_id", key.Id.ToString()),
        ], AuthSchemes.ApiKey);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
