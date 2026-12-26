using System.Security.Cryptography;
using System.Text;

namespace InfluxdbManager.Core;

public sealed partial class ConnectionStore
{
    private static bool UsesAuthentication(ConnectionProfile profile) =>
        profile.UseToken || !string.IsNullOrEmpty(profile.UserName);

    // Bind protected data to the exact saved identity, endpoint and opt-in.
    // Name and database can be edited without accidentally changing credentials.
    private static byte[] Entropy(SavedConnection entry) => SHA256.HashData(Encoding.UTF8.GetBytes(
        "InfluxdbManager/credential/v1\0" + entry.Id.ToString("N") + "\0" +
        ConnectionProfile.Serialize(entry.Profile with { Name = "", Database = null }) + "\0" + entry.AllowHttpAuth));

    public SavedConnection WithCredential(SavedConnection entry, string password, bool allowHttpAuth)
    {
        var endpoint = entry.Profile.ValidateEndpoint();
        if (password.Length > 4096 || password.Any(char.IsControl) ||
            (entry.Profile.UseToken && password.Any(c => c < 33 || c > 126)) ||
            (!UsesAuthentication(entry.Profile) && password.Length != 0))
            throw new ArgumentException("Invalid authentication credentials.");
        var next = entry with { ProtectedCredential = null, AllowHttpAuth = false };
        if (!UsesAuthentication(entry.Profile)) return next;
        // An empty token means not saved yet. An empty Basic password is legitimate.
        if (entry.Profile.UseToken && password.Length == 0) return next;
        next = next with { AllowHttpAuth = endpoint.Scheme == Uri.UriSchemeHttp && allowHttpAuth };
        if (entry.ProtectedCredential is not null && entry.AllowHttpAuth == next.AllowHttpAuth &&
            TryReadCredential(entry, out var previous) && previous == password)
            return next with { ProtectedCredential = entry.ProtectedCredential };
        var bytes = Encoding.UTF8.GetBytes("v1:" + password);
        try { return next with { ProtectedCredential = Convert.ToBase64String(Protect(bytes, Entropy(next), true)) }; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public bool TryReadCredential(SavedConnection entry, out string password)
    {
        password = "";
        if (entry.ProtectedCredential is null || !UsesAuthentication(entry.Profile)) return false;
        try
        {
            var bytes = Protect(Convert.FromBase64String(entry.ProtectedCredential), Entropy(entry), false);
            try
            {
                var decoded = new UTF8Encoding(false, true).GetString(bytes);
                if (!decoded.StartsWith("v1:", StringComparison.Ordinal)) return false;
                password = decoded[3..];
                return true;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or DecoderFallbackException)
        { return false; }
    }

    private byte[] Protect(byte[] bytes, byte[] entropy, bool encrypt)
    {
        if (_testProtector is not null) return _testProtector(bytes, entropy, encrypt);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Credential storage requires Windows DPAPI.");
        return encrypt ? ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser)
            : ProtectedData.Unprotect(bytes, entropy, DataProtectionScope.CurrentUser);
    }

    // Non-Windows UI fixture only. Never use this path for real user profiles.
    // Windows managed and Native AOT tests exercise actual DPAPI.
    internal static ConnectionStore ForSmokeTests(string path)
    {
        if (OperatingSystem.IsWindows()) return new(path);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        return new(path, (bytes, entropy, encrypt) =>
        {
            using var aes = new AesGcm(key, 16);
            if (encrypt)
            {
                var result = new byte[28 + bytes.Length];
                RandomNumberGenerator.Fill(result.AsSpan(0, 12));
                aes.Encrypt(result.AsSpan(0, 12), bytes, result.AsSpan(28), result.AsSpan(12, 16), entropy);
                return result;
            }
            if (bytes.Length < 28) throw new CryptographicException("Invalid fixture envelope.");
            var plain = new byte[bytes.Length - 28];
            aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain, entropy);
            return plain;
        });
    }
}
