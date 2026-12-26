using InfluxdbManager.Core;

// Explicit opt-in against a disposable, loopback-only instance populated by the fixture script.
// The credentials below are synthetic and must never be used with a real account.
internal static class RealInfluxFixture
{
    internal static async Task VerifyAsync(int port)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        string url = $"http://127.0.0.1:{port}";
        using var admin = new InfluxHttpClient(new("fixture", url, UserName: "fixture_admin"), "fixture_admin_pw", true);
        var ping = await admin.PingAsync();
        Require(ping.Version == "1.12.3", "Expected InfluxDB 1.12.3.");
        var names = await admin.ListDatabasesAsync();
        Require(names.Contains("allowed_db") && names.Contains("forbidden_db"), "Admin list missing fixture databases.");
        using var reader = new InfluxHttpClient(new("fixture", url, "allowed_db", "fixture_reader"), "fixture_reader_pw", true);
        var measurements = await reader.ProbeConfiguredDatabaseAsync();
        Require(measurements.Contains("fixture_measurement"), "Scoped measurement metadata missing.");
        using var forbidden = new InfluxHttpClient(new("fixture", url, "forbidden_db", "fixture_reader"), "fixture_reader_pw", true);
        try { await forbidden.ProbeConfiguredDatabaseAsync(); throw new Exception("Forbidden database was accepted."); }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        using var wrong = new InfluxHttpClient(new("fixture", url, "allowed_db", "fixture_reader"), "incorrect", true);
        try { await wrong.ProbeConfiguredDatabaseAsync(); throw new Exception("Invalid password was accepted."); }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        Console.WriteLine("PASS: real InfluxDB 1.12.3 administrator database list, reader metadata, denied database and invalid password.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
