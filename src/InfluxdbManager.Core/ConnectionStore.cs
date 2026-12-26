using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfluxdbManager.Core;

public sealed record SavedConnection(Guid Id, ConnectionProfile Profile, string? ProtectedCredential = null, bool AllowHttpAuth = false);
public sealed record ConnectionSnapshot(IReadOnlyList<SavedConnection> Items, string Revision);

internal sealed record ConnectionDocument(int Version, SavedConnection[] Items);

[JsonSerializable(typeof(ConnectionDocument))]
internal partial class ConnectionDocumentContext : JsonSerializerContext { }

/// <summary>Versioned, bounded profile file; credentials encrypted for the current Windows user; exports remain secret-free.</summary>
public sealed partial class ConnectionStore
{
    private const int Limit = 1024 * 1024;
    private readonly string _path;
    private readonly Func<byte[], byte[], bool, byte[]>? _testProtector;

    public ConnectionStore(string path) => _path = Path.GetFullPath(path);
    private ConnectionStore(string path, Func<byte[], byte[], bool, byte[]> protector) : this(path) => _testProtector = protector;

    public string ConfigurationDirectory => Path.GetDirectoryName(_path)!;

    public static ConnectionStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "InfluxdbManager", "connections.json"));

    public ConnectionSnapshot Load()
    {
        byte[]? data = ReadBytes();
        if (data is null) return new(Array.Empty<SavedConnection>(), "");
        var document = JsonSerializer.Deserialize(data, ConnectionDocumentContext.Default.ConnectionDocument)
            ?? throw new InvalidDataException("连接配置内容为空。");
        if (document.Version is not (1 or 2) || document.Items is null)
            throw new InvalidDataException("连接配置版本不受支持。");
        Validate(document.Items);
        if (document.Version == 1 && document.Items.Any(x => x.ProtectedCredential is not null || x.AllowHttpAuth))
            throw new InvalidDataException("旧版连接配置包含未知认证字段。");
        return new(Array.AsReadOnly(document.Items), Revision(data));
    }

    public ConnectionSnapshot Save(IEnumerable<SavedConnection> items, string expectedRevision)
    {
        var list = items.ToArray();
        Validate(list);
        var data = JsonSerializer.SerializeToUtf8Bytes(new ConnectionDocument(2, list),
            ConnectionDocumentContext.Default.ConnectionDocument);
        if (data.Length > Limit) throw new InvalidDataException("连接配置过大。");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var fileLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var existing = Load(); // also refuses to overwrite malformed/unknown-version content
        if (!StringComparer.Ordinal.Equals(existing.Revision, expectedRevision))
            throw new InvalidOperationException("连接配置已被其他窗口修改，请重启程序重新加载。");
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return new(Array.AsReadOnly(list), Revision(data));
    }

    private byte[]? ReadBytes()
    {
        FileStream file;
        try { file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        using (file)
        {
            if (file.Length > Limit) throw new InvalidDataException("连接配置过大。");
            var data = new byte[(int)file.Length];
            file.ReadExactly(data);
            if (file.ReadByte() != -1) throw new InvalidDataException("连接配置在读取时变化。");
            return data;
        }
    }

    private static string Revision(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    internal static void Validate(SavedConnection[] items)
    {
        if (items.Length > 500) throw new InvalidDataException("最多保存 500 个连接。");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) || item.Profile is null ||
                string.IsNullOrWhiteSpace(item.Profile.Name) || item.Profile.Name.Length > 128 ||
                item.Profile.Name.Any(char.IsControl) || !names.Add(item.Profile.Name.Trim()))
                throw new InvalidDataException("连接标识或名称无效、重复。");
            if (item.Profile.Address is null || item.Profile.Address.Length > 2048 ||
                item.Profile.Database?.Length > 256 || item.Profile.UserName?.Length > 256 ||
                item.Profile.Database?.Any(char.IsControl) == true || item.Profile.UserName?.Any(char.IsControl) == true ||
                item.Profile.UserName?.Contains(':') == true)
                throw new InvalidDataException("连接字段无效或过长。");
            var endpoint = item.Profile.ValidateEndpoint();
            if (item.ProtectedCredential is { Length: > 65536 } ||
                (item.AllowHttpAuth && (endpoint.Scheme != Uri.UriSchemeHttp || item.ProtectedCredential is null)))
                throw new InvalidDataException("认证配置无效。");
        }
    }
}
