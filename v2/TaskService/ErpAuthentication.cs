using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace TaskService;

internal static class ErpAuthentication
{
    public const string Management = "ErpManagement";
    public const string Access = "ErpAccess";
    public const string TenantScope = "tenants:manage";
    public const string CustomerScope = "customers:sync";
    public const string RequestScope = "requests:exchange";
    public const string UserScope = "users:manage";
    public const string AccessScopes = TenantScope + " " + CustomerScope + " " + RequestScope + " " + UserScope;

    public static bool HasScope(ClaimsPrincipal principal, string scope) =>
        principal.FindFirst("scope")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope, StringComparer.Ordinal) == true;
    public const int AccessLifetime = 300;
    public const int ProofLifetime = 60;
    public const int ProofFutureSkew = 30;
    private const string TokenType = "taskservice-erp-at+jwt";
    private static readonly JsonWebTokenHandler Jwt = new() { MaximumTokenSizeInBytes = 4096 };

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>("Erp:Enabled");

    public static string? ReadBearer(HttpRequest request)
    {
        var headers = request.Headers.Authorization;
        return headers.Count == 1 && headers[0] is { Length: <= 4103 } header &&
            AuthenticationHeaderValue.TryParse(header, out var value) &&
            value.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? value.Parameter : null;
    }

    public static byte[]? Decode(string? text, int size)
    {
        if (text is null || text.Length != (size * 8 + 5) / 6 ||
            !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        var bytes = WebEncoders.Base64UrlDecode(text);
        return bytes.Length == size && WebEncoders.Base64UrlEncode(bytes) == text ? bytes : null;
    }

    public static byte[]? ReadPublicKey(string? text)
    {
        if (Decode(text, 91) is not { } publicKey) return null;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out var read);
            return read == publicKey.Length && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7" &&
                key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(publicKey) ? publicKey : null;
        }
        catch (CryptographicException) { return null; }
    }

    public static bool Verify(byte[] keyBytes, string issuer, Guid installation, long timestamp, string nonce, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(keyBytes, out _);
        var message = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"taskservice-erp-proof-v1\n{issuer}/api/erp/v1/token\n{installation:D}\n{timestamp}\n{nonce}"));
        return key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public static ErpTokenSettings? TokenSettings(IConfiguration config)
    {
        if (!Enabled(config) || config["Erp:Issuer"] is not { Length: <= 200 } issuer ||
            !Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.GetLeftPart(UriPartial.Authority) != issuer || uri.UserInfo.Length != 0 ||
            Decode(config["Erp:AccessTokenKey"], 32) is not { } key) return null;
        return new(issuer, new SymmetricSecurityKey(key));
    }

    public static string Issue(ErpTokenSettings settings, Guid installationId, Guid companyId, int keyVersion,
        int companyRevision, DateTimeOffset now) => Jwt.CreateToken(new SecurityTokenDescriptor
    {
        TokenType = TokenType,
        Issuer = settings.Issuer,
        Audience = settings.Audience,
        IssuedAt = now.UtcDateTime,
        NotBefore = now.UtcDateTime,
        Expires = now.AddSeconds(AccessLifetime).UtcDateTime,
        SigningCredentials = new(settings.Key, SecurityAlgorithms.HmacSha256),
        Claims = new Dictionary<string, object>
        {
            ["sub"] = installationId.ToString("D"), ["company_id"] = companyId.ToString("D"),
            ["key_version"] = keyVersion, ["company_revision"] = companyRevision, ["scope"] = AccessScopes
        }
    });

    public static Task<TokenValidationResult> Validate(string token, ErpTokenSettings settings) => Jwt.ValidateTokenAsync(token,
        new TokenValidationParameters
        {
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ValidTypes = [TokenType],
            ValidIssuer = settings.Issuer, ValidAudience = settings.Audience, IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, RequireExpirationTime = true,
            ValidateIssuerSigningKey = true, IssuerSigningKey = settings.Key, ClockSkew = TimeSpan.Zero,
            AuthenticationType = Access
        });

    public static bool ValidScope(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

internal sealed record ErpTokenSettings(string Issuer, SymmetricSecurityKey Key)
{
    public string Audience => Issuer + "/api/erp/v1";
}

internal abstract class ErpBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected AuthenticateResult Accept(ClaimsIdentity identity) =>
        AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return ApiProblem.Error(401, "invalid_bearer", "A valid bearer credential is required.").ExecuteAsync(Context);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        ApiProblem.Denied().ExecuteAsync(Context);
}

internal sealed class ErpManagementHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, IConfiguration config) : ErpBearerHandler(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var bearer = ErpAuthentication.ReadBearer(Request)?.Split('.', 2);
        if (!Request.IsHttps || !ErpAuthentication.Enabled(config) || bearer is not { Length: 2 } ||
            !ErpAuthentication.ValidScope(bearer[0]) || ErpAuthentication.Decode(bearer[1], 32) is not { } secret)
            return Task.FromResult(AuthenticateResult.NoResult());
        var keyId = bearer[0].ToLowerInvariant();
        var credentials = config.GetSection("Erp:Management:Credentials:" + keyId);
        var scope = credentials["Scope"];
        if (!ErpAuthentication.ValidScope(scope) || ErpAuthentication.Decode(credentials["SecretSha256"], 32) is not { } digest ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(secret), digest))
            return Task.FromResult(AuthenticateResult.Fail("Invalid management credential."));
        return Task.FromResult(Accept(new ClaimsIdentity([new Claim("management_scope", scope!),
            new Claim("sub", keyId)], Scheme.Name)));
    }
}

internal sealed class ErpAccessHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, IConfiguration config) : ErpBearerHandler(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.IsHttps || ErpAuthentication.ReadBearer(Request) is not { } bearer || ErpAuthentication.TokenSettings(config) is not { } settings)
            return AuthenticateResult.NoResult();
        var validation = await ErpAuthentication.Validate(bearer, settings);
        return validation.IsValid ? Accept(validation.ClaimsIdentity) : AuthenticateResult.Fail("Invalid ERP access token.");
    }
}
