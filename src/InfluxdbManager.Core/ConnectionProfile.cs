using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfluxdbManager.Core;

// This persisted record intentionally contains no password or token.
// Local encrypted credentials belong to SavedConnection, not portable profiles.
public sealed record ConnectionProfile(string Name, string Address, string? Database = null, string? UserName = null, bool UseToken = false, bool MiniInflux = false)
{
    public Uri ValidateEndpoint()
    {
        if (UseToken && !string.IsNullOrEmpty(UserName))
            throw new ArgumentException("Token authentication does not use a username.");
        if (string.IsNullOrWhiteSpace(Name))
            throw new ArgumentException("Connection name is required.");
        if (!Uri.TryCreate(Address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Use an HTTP(S) server address without credentials, query or fragment.");
        return uri;
    }

    public static string Serialize(ConnectionProfile profile) =>
        JsonSerializer.Serialize(profile, ProfileJsonContext.Default.ConnectionProfile);

    public static ConnectionProfile Deserialize(string json) =>
        JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ConnectionProfile)
        ?? throw new JsonException("Connection profile is null.");
}

[JsonSerializable(typeof(ConnectionProfile))]
internal partial class ProfileJsonContext : JsonSerializerContext { }
