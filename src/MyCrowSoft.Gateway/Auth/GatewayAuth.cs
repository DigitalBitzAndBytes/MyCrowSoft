using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using MyCrowSoft.Core.Config;

namespace MyCrowSoft.Gateway.Auth;

/// <summary>
/// Gateway authentication — maps to OpenClaw's gateway auth system.
/// Supports token auth, password auth, and Tailscale identity headers.
/// </summary>
public sealed class GatewayAuth
{
    private readonly GatewayAuthConfig _config;
    private readonly ILogger<GatewayAuth> _logger;
    private readonly string _token;

    public GatewayAuth(GatewayAuthConfig config, ILogger<GatewayAuth> logger)
    {
        _config = config;
        _logger = logger;

        // Generate token if not configured
        _token = config.Token ?? GenerateToken();
    }

    public string Token => _token;

    public AuthResult Authenticate(string? authHeader, string? tailscaleUser = null)
    {
        // Tailscale identity (Serve mode — trusted headers from Tailscale proxy)
        if (_config.AllowTailscale && tailscaleUser is not null)
        {
            _logger.LogDebug("[Auth] Tailscale identity: {User}", tailscaleUser);
            return AuthResult.Success(tailscaleUser);
        }

        if (authHeader is null)
            return AuthResult.Failure("Missing authorization header");

        // Bearer token auth
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authHeader["Bearer ".Length..].Trim();
            if (CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(token),
                System.Text.Encoding.UTF8.GetBytes(_token)))
            {
                return AuthResult.Success("token");
            }
            return AuthResult.Failure("Invalid token");
        }

        // Basic auth (password mode)
        if (_config.Mode == "password" && _config.Password is not null &&
            authHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            var decoded = System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(authHeader["Basic ".Length..].Trim()));
            var parts = decoded.Split(':', 2);

            if (parts.Length == 2 && parts[1] == _config.Password)
                return AuthResult.Success(parts[0]);

            return AuthResult.Failure("Invalid password");
        }

        return AuthResult.Failure("Unsupported auth method");
    }

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
    }
}

public record AuthResult
{
    public bool Authenticated { get; init; }
    public string? Identity { get; init; }
    public string? Error { get; init; }

    public static AuthResult Success(string identity) => new() { Authenticated = true, Identity = identity };
    public static AuthResult Failure(string error) => new() { Authenticated = false, Error = error };
}
