using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MyCrowSoft.Core.Security;

/// <summary>
/// Credential store — encrypted storage for API keys, OAuth tokens, and secrets.
/// Maps to OpenClaw's ~/.openclaw/credentials/ system.
/// 
/// Storage: ~/.mycrowsoft/credentials/
/// Encryption: AES-256-GCM with key derived from machine identity + user passphrase
/// 
/// Credential types:
///   - API keys (Anthropic, OpenAI, ElevenLabs, etc.)
///   - OAuth tokens (Google, Slack, etc.)
///   - Bot tokens (Telegram, Discord, etc.)
///   - Custom secrets
/// </summary>
public sealed class CredentialStore
{
    private readonly string _credDir;
    private readonly byte[] _encryptionKey;
    private readonly ILogger<CredentialStore> _logger;
    private readonly Dictionary<string, string> _cache = new();

    public CredentialStore(string credDir, string? passphrase, ILogger<CredentialStore> logger)
    {
        _credDir = credDir;
        _logger = logger;
        Directory.CreateDirectory(credDir);

        // Derive encryption key from machine ID + passphrase
        var machineId = GetMachineId();
        var salt = Encoding.UTF8.GetBytes($"mycrowsoft:{machineId}");
        var input = Encoding.UTF8.GetBytes(passphrase ?? "default-mycrowsoft-key");
        _encryptionKey = Rfc2898DeriveBytes.Pbkdf2(input, salt, 100_000, HashAlgorithmName.SHA256, 32);
    }

    /// <summary>Store a credential securely.</summary>
    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        var encrypted = Encrypt(value);
        var filePath = GetPath(key);
        await File.WriteAllBytesAsync(filePath, encrypted, ct);
        _cache[key] = value;
        _logger.LogDebug("[Credentials] Stored: {Key}", key);
    }

    /// <summary>Retrieve a credential. Returns null if not found.</summary>
    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(key, out var cached))
            return cached;

        var filePath = GetPath(key);
        if (!File.Exists(filePath)) return null;

        try
        {
            var encrypted = await File.ReadAllBytesAsync(filePath, ct);
            var value = Decrypt(encrypted);
            _cache[key] = value;
            return value;
        }
        catch (CryptographicException)
        {
            _logger.LogWarning("[Credentials] Failed to decrypt {Key} — wrong passphrase?", key);
            return null;
        }
    }

    /// <summary>Delete a credential.</summary>
    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        var filePath = GetPath(key);
        if (File.Exists(filePath)) File.Delete(filePath);
        _cache.Remove(key);
        return Task.CompletedTask;
    }

    /// <summary>List all stored credential keys.</summary>
    public IReadOnlyList<string> ListKeys()
    {
        if (!Directory.Exists(_credDir)) return [];
        return Directory.GetFiles(_credDir, "*.enc")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(k => k)
            .ToList();
    }

    /// <summary>Check if a credential exists.</summary>
    public bool Exists(string key) => File.Exists(GetPath(key));

    /// <summary>
    /// Get a credential, falling back to environment variable.
    /// Convention: key "anthropic_api_key" checks env ANTHROPIC_API_KEY.
    /// </summary>
    public async Task<string?> GetOrEnvAsync(string key, CancellationToken ct = default)
    {
        var value = await GetAsync(key, ct);
        if (value is not null) return value;

        var envKey = key.ToUpperInvariant();
        return Environment.GetEnvironmentVariable(envKey);
    }

    // ── Encryption ───────────────────────────────────────────────────

    private byte[] Encrypt(string plaintext)
    {
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ciphertext = new byte[plaintextBytes.Length];

        using var aes = new AesGcm(_encryptionKey, 16);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        // Format: [nonce (12)] [tag (16)] [ciphertext]
        var result = new byte[12 + 16 + ciphertext.Length];
        nonce.CopyTo(result, 0);
        tag.CopyTo(result, 12);
        ciphertext.CopyTo(result, 28);
        return result;
    }

    private string Decrypt(byte[] data)
    {
        var nonce = data[..12];
        var tag = data[12..28];
        var ciphertext = data[28..];
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(_encryptionKey, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return Encoding.UTF8.GetString(plaintext);
    }

    private string GetPath(string key) =>
        Path.Combine(_credDir, $"{SanitizeKey(key)}.enc");

    private static string SanitizeKey(string key) =>
        string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_'));

    private static string GetMachineId()
    {
        // Try various machine identity sources
        try
        {
            if (File.Exists("/etc/machine-id"))
                return File.ReadAllText("/etc/machine-id").Trim();
            if (File.Exists("/var/lib/dbus/machine-id"))
                return File.ReadAllText("/var/lib/dbus/machine-id").Trim();
        }
        catch { }

        return Environment.MachineName;
    }
}
