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
        Require((await reader.ListMeasurementsPageAsync("allowed_db", 1)).SequenceEqual(listed.Skip(1)), "Measurement offset ignored.");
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
        int streamedRows = 0, chunks = 0;
        var sites = new HashSet<string>(StringComparer.Ordinal);
        var uniqueValues = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var chunk in reader.ExecuteReadOnlyAsync("allowed_db", "SELECT value FROM stream_measurement GROUP BY site"))
        {
            chunks++;
            Require(chunk.SeriesName == "stream_measurement" && chunk.Page.RowCount <= 200, "Invalid chunk shape.");
            sites.Add(chunk.Tags.Single(x => x.Key == "site").Value);
            int valueIndex = Array.IndexOf(chunk.Page.Columns.ToArray(), "value");
            for (int r = 0; r < chunk.Page.RowCount; r++)
                Require(uniqueValues.Add(chunk.Page.GetValue(r, valueIndex).Value!), "Duplicate streamed value.");
            streamedRows += chunk.Page.RowCount;
        }
        Require(streamedRows == 450 && chunks >= 4 && sites.SetEquals(["alpha", "beta"]), "Real multi-series stream incomplete.");
        string exportDir = Path.Combine(Path.GetTempPath(), "influx-real-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            using var disk = new QueryResultSpool(exportDir);
            await foreach (var chunk in reader.ExecuteReadOnlyAsync("allowed_db", "SELECT value FROM stream_measurement GROUP BY site"))
                await disk.AppendAsync(chunk);
            await disk.CompleteAsync();
            Require(disk.RowCount == 450 && disk.PageCount >= 4 &&
                (await disk.ReadPageAsync(disk.PageCount - 1)).Page.RowCount > 0, "Real disk pagination incomplete.");
            var json = await QueryExport.WriteAsync(disk.ReadAllAsync(), Path.Combine(exportDir,"all.json"), QueryExportFormat.Json);
            var csv = await QueryExport.WriteAsync(disk.ReadAllAsync(), Path.Combine(exportDir,"all-long.csv"), QueryExportFormat.Csv);
            var wide = await QueryExport.WriteAsync(reader.ExecuteReadOnlyAsync("allowed_db", "SELECT value FROM stream_measurement GROUP BY site"),
                Path.Combine(exportDir,"all-wide.csv"), QueryExportFormat.CsvWide);
            Require(json.Rows == 450 && csv.Rows == 450 && wide.Rows == 450, "Full export rows mismatch.");
            using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(exportDir,"all.json")));
            var exportChunks = doc.RootElement.GetProperty("chunks");
            var exportedValues = exportChunks.EnumerateArray().SelectMany(c => c.GetProperty("rows").EnumerateArray()
                .Select(r => r[1].GetRawText())).ToHashSet();
            Require(exportedValues.SetEquals(uniqueValues), "Real JSON export values changed.");
            Require(File.ReadLines(Path.Combine(exportDir,"all-wide.csv")).Count() == 451, "Wide CSV row count mismatch.");
        }
        finally { Directory.Delete(exportDir, recursive:true); }

        try
        {
            await foreach (var _ in reader.ExecuteReadOnlyAsync("allowed_db", "SELECT * FROM forbidden_db..not_visible")) { }
            throw new Exception("Cross-database query accepted.");
        }
        catch (ArgumentException) { }
        using var forbidden = new InfluxHttpClient(new("fixture", url, "forbidden_db", "fixture_reader"), "fixture_reader_pw", true);
        try { await forbidden.ProbeConfiguredDatabaseAsync(); throw new Exception("Forbidden database was accepted."); }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        using var wrong = new InfluxHttpClient(new("fixture", url, "allowed_db", "fixture_reader"), "incorrect", true);
        try { await wrong.ProbeConfiguredDatabaseAsync(); throw new Exception("Invalid password was accepted."); }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        Console.WriteLine("PASS: real InfluxDB 1.12.3 administrator database list, reader RP, measurement pagination, field/tag/series metadata, bounded preview and 450-row multi-series chunked query, disk pagination and JSON/CSV full exports, denied database and invalid password.");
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
