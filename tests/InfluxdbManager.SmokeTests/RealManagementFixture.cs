using System.Net.Http.Headers;
using System.Text;
using InfluxdbManager.Core;

/// <summary>Destructive test commands only against the fresh loopback instances launched by fixture scripts.</summary>
internal static class RealManagementFixture
{
    internal static async Task VerifyAsync(int port, bool mini, string? readToken = null)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        string url = $"http://127.0.0.1:{port}";
        using var admin = new InfluxHttpClient(new("fixture",url,UserName:"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        var ping = await admin.PingAsync();
        Require(mini ? ping.Version == "0.11.0.0" : ping.Version == "1.12.3", "Unexpected backend version.");
        // Refuse any endpoint not populated with the exact test fixture.
        Require((await admin.ListDatabasesAsync()).Contains("allowed_db") &&
                (await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount == 1,
                "Fixture sentinel absent.");
        using var reader = mini
            ? new InfluxHttpClient(new("fixture",url,"allowed_db",UseToken:true,MiniInflux:true),readToken,true)
            : new InfluxHttpClient(new("fixture",url,"allowed_db","fixture_reader"),"fixture_reader_pw",true);
        Require((await reader.ProbeConfiguredDatabaseAsync()).Contains("fixture_measurement"), "Reader metadata failed.");
        try
        {
            await reader.ExecuteManagementAsync(ManagementCommand.DropMeasurement("allowed_db","fixture_measurement"));
            throw new Exception("Reader mutation allowed.");
        }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        Require((await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount == 1, "Denied mutation altered sentinel.");
        string db = "manager_fixture_" + Guid.NewGuid().ToString("N");
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"fixture_rp","30d",1));
            throw new Exception("CREATE RP implicitly created a database.");
        }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.TargetMissing or InfluxFailure.ServerError or InfluxFailure.HttpStatus) { }
        Require(!(await admin.ListDatabasesAsync()).Contains(db),"CREATE RP implicitly created a database.");
        await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db));
        Require((await admin.ListDatabasesAsync()).Contains(db), "CREATE DATABASE not persisted.");
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"fixture_rp","30d",1,mini ? null : "1h",true));
            try { await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"fixture_rp","30d",1)); throw new Exception("Duplicate RP create allowed."); }
            catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.TargetExists) { }
            if (mini)
            {
                try { await admin.ExecuteManagementAsync(ManagementCommand.AlterRetentionPolicy(db,"fixture_rp","60d",2,"1h")); throw new Exception("MiniInflux advanced management falsely supported."); }
                catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.Unsupported) { }
            }
            var rp = await admin.ListRetentionPoliciesAsync(db);
            Require(Has(rp,"name","fixture_rp") && Has(rp,"default","true","fixture_rp"),"CREATE RP/default not persisted.");
            await admin.ExecuteManagementAsync(ManagementCommand.AlterRetentionPolicy(db,"fixture_rp","60d",1,mini ? null : "2h"));
            var changed = await admin.ListRetentionPoliciesAsync(db);
            Require(!Value(rp,"duration","fixture_rp").Equals(Value(changed,"duration","fixture_rp"),StringComparison.Ordinal) &&
                (mini || !Value(rp,"shardGroupDuration","fixture_rp").Equals(Value(changed,"shardGroupDuration","fixture_rp"),StringComparison.Ordinal)),
                "ALTER RP duration or shard duration unchanged.");
            using var raw = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect=false, UseProxy=false });
            raw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture_admin:fixture_admin_pw")));
            long nowNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000 + 123;
            using var response = await raw.PostAsync(url + "/write?db=" + db + "&rp=fixture_rp&precision=ns",
                new StringContent($"first,site=a value=9007199254740993i {nowNs}\nsecond,site=b value=2i\nkeep,site=c value=3i"));
            response.EnsureSuccessStatusCode();
            using var otherRp = await raw.PostAsync(url + "/write?db=" + db + "&rp=autogen",
                new StringContent("first,site=other value=4i"));
            otherRp.EnsureSuccessStatusCode();
            var first = await admin.ReadMeasurementPreviewAsync(db,"first");
            Require(first.RowCount == 1 && first.GetValue(0,Array.IndexOf(first.Columns.ToArray(),"value")).Value == "9007199254740993", "Int64 precision lost.");
            var streamed = new List<QueryStreamChunk>();
            await foreach (var chunk in admin.ExecuteReadOnlyAsync(db,"SELECT value FROM first")) streamed.Add(chunk);
            Require(streamed.Sum(x=>x.Page.RowCount)==1,"Real chunked query lost data.");
            var chunkPage = streamed.Single(x=>x.Page.RowCount==1).Page;
            Require(chunkPage.GetValue(0,Array.IndexOf(chunkPage.Columns.ToArray(),"value")).Value=="9007199254740993",
                "Chunked query lost exact Int64.");
            // Validate nanosecond preservation rather than converting to DateTime's 100ns precision.
            var epoch = first.GetValue(0,Array.IndexOf(first.Columns.ToArray(),"time")).Value!;
            var expectedIso = DateTimeOffset.FromUnixTimeMilliseconds(nowNs/1_000_000).ToString("yyyy-MM-dd'T'HH:mm:ss.fff",System.Globalization.CultureInfo.InvariantCulture) + "000123Z";
            Require(epoch == expectedIso || epoch == nowNs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Buffered timestamp lost nanoseconds: " + epoch);
            var streamedTime = chunkPage.GetValue(0,Array.IndexOf(chunkPage.Columns.ToArray(),"time")).Value!;
            Require(streamedTime == expectedIso || streamedTime == nowNs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Chunked timestamp lost nanoseconds: " + streamedTime);
            await admin.ExecuteManagementAsync(ManagementCommand.DropMeasurementSeries(db,"first"));
            Require((await admin.ReadMeasurementPreviewAsync(db,"first")).RowCount == 0 &&
                    (await admin.ReadMeasurementPreviewAsync(db,"second")).RowCount == 1, "DROP SERIES target isolation failed.");
            int rowsOtherRp = 0;
            await foreach(var chunk in admin.ExecuteReadOnlyAsync(db,"SELECT value FROM \"autogen\".\"first\""))
                rowsOtherRp += chunk.Page.RowCount;
            Require(rowsOtherRp == 0, "DROP SERIES left data in another RP.");
            await admin.ExecuteManagementAsync(ManagementCommand.DropMeasurement(db,"second"));
            Require((await admin.ReadMeasurementPreviewAsync(db,"second")).RowCount == 0 &&
                    (await admin.ReadMeasurementPreviewAsync(db,"keep")).RowCount == 1, "DROP MEASUREMENT target isolation failed.");
            await admin.ExecuteManagementAsync(ManagementCommand.AlterRetentionPolicy(db,"autogen","INF",1,makeDefault:true));
            await admin.ExecuteManagementAsync(ManagementCommand.DropRetentionPolicy(db,"fixture_rp"));
            Require(!Has(await admin.ListRetentionPoliciesAsync(db),"name","fixture_rp"), "DROP RP not persisted.");
        }
        finally { await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db)); }
        Require(!(await admin.ListDatabasesAsync()).Contains(db) &&
            (await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount == 1, "DROP DATABASE isolation failed.");
        Console.WriteLine($"PASS: {(mini ? "MiniInflux v0.11.0" : "InfluxDB 1.12.3")} typed POST database/RP/default/measurement/series lifecycle, reader denial, exact Int64 and sentinel isolation.");
    }

    private static string Value(QueryResultPage page,string col,string name)
    {
        int n = Array.IndexOf(page.Columns.ToArray(),"name"), c = Array.IndexOf(page.Columns.ToArray(),col);
        if (n < 0 || c < 0) throw new Exception("Missing RP column: " + col);
        for (int r=0;r<page.RowCount;r++) if (page.GetValue(r,n).Value==name) return page.GetValue(r,c).Value ?? "";
        throw new Exception("Missing RP: " + name);
    }
    private static bool Has(QueryResultPage page,string col,string value,string? policy=null)
    {
        if (policy is not null) return Value(page,col,policy)==value;
        int c = Array.IndexOf(page.Columns.ToArray(),col);
        return c>=0 && Enumerable.Range(0,page.RowCount).Any(r=>page.GetValue(r,c).Value==value);
    }
    private static void Require(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
}
