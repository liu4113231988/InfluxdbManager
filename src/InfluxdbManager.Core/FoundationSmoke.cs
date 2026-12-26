namespace InfluxdbManager.Core;

public static class FoundationSmoke
{
    public static void Verify()
    {
        InfluxHttpSmoke.VerifyAsync().GetAwaiter().GetResult();
        ManagementSmoke.VerifyAsync().GetAwaiter().GetResult();
        AdvancedManagementSmoke.Verify();
        ServerAdministrationSmoke.VerifyAsync().GetAwaiter().GetResult();
        WriteAndConfigSmoke.VerifyAsync().GetAwaiter().GetResult();
        EditorAndResultSmoke.VerifyAsync().GetAwaiter().GetResult();
        QueryStreamSmoke.VerifyAsync().GetAwaiter().GetResult();
        QueryExportSmoke.VerifyAsync().GetAwaiter().GetResult();
        ConnectionStoreSmoke.Verify();
        var profile = new ConnectionProfile("测试", "https://localhost:8086/", "metrics", "reader");
        if (ConnectionProfile.Deserialize(ConnectionProfile.Serialize(profile)) != profile ||
            profile.ValidateEndpoint().Port != 8086)
            throw new InvalidOperationException("Profile JSON or endpoint roundtrip failed.");

        foreach (var address in new[] { "file:///tmp/test", "ftp://localhost", "https://u:p@localhost", "https://localhost?p=secret", "https://localhost/#secret" })
        {
            try { (profile with { Address = address }).ValidateEndpoint(); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("Unsafe endpoint accepted.");
        }
    }
}
