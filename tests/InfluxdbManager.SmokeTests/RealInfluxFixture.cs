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
        var listed = await reader.ListMeasurementsAsync("allowed_db");
        Require(listed.Contains("fixture_measurement"), "Measurement list missing.");
        Require((await reader.ListMeasurementsPageAsync("allowed_db", 1)).Count == 0, "Measurement offset ignored.");
        var rps = await reader.ListRetentionPoliciesAsync("allowed_db");
        Require(HasValue(rps, "name", "autogen"), "Default retention policy missing.");
        var fields = await reader.ListFieldKeysAsync("allowed_db", "fixture_measurement");
        Require(HasValue(fields, "fieldKey", "value") && HasValue(fields, "fieldType", "integer"), "Field metadata missing.");
        var tags = await reader.ListTagKeysAsync("allowed_db", "fixture_measurement");
        Require(HasValue(tags, "tagKey", "site"), "Tag metadata missing.");
        var series = await reader.ListSeriesAsync("allowed_db", "fixture_measurement");
        Require(HasValue(series, "key", "fixture_measurement,site=alpha"), "Series missing.");
        var values = await reader.ListTagValuesAsync("allowed_db", "fixture_measurement", "site");
        Require(HasValue(values, "value", "alpha"), "Tag value missing.");
        try { await reader.ListFieldKeysAsync("forbidden_db", "not_visible"); throw new Exception("Metadata scope violation."); }
        catch (InvalidOperationException) { }
        var page = await reader.ReadMeasurementPreviewAsync("allowed_db", "fixture_measurement");
        int column = Array.IndexOf(page.Columns.ToArray(), "value");
        Require(page.RowCount == 1 && column >= 0 && page.GetValue(0, column).Value == "1", "Real server preview mismatch.");
        try { await reader.ReadMeasurementPreviewAsync("forbidden_db", "not_visible"); throw new Exception("Scope violation."); }
        catch (InvalidOperationException) { }
        using var forbidden = new InfluxHttpClient(new("fixture", url, "forbidden_db", "fixture_reader"), "fixture_reader_pw", true);
        try { await forbidden.ProbeConfiguredDatabaseAsync(); throw new Exception("Forbidden database was accepted."); }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        using var wrong = new InfluxHttpClient(new("fixture", url, "allowed_db", "fixture_reader"), "incorrect", true);
        try { await wrong.ProbeConfiguredDatabaseAsync(); throw new Exception("Invalid password was accepted."); }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        Console.WriteLine("PASS: real InfluxDB 1.12.3 administrator database list, reader RP, measurement pagination, field/tag/series metadata and bounded preview, denied database and invalid password.");
    }

    private static bool HasValue(QueryResultPage page, string column, string value)
    {
        int i = Array.IndexOf(page.Columns.ToArray(), column);
        return i >= 0 && Enumerable.Range(0, page.RowCount).Any(r => page.GetValue(r, i).Value == value);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
