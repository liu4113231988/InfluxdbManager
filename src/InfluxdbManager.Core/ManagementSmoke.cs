using System.Net;
using System.Text;

namespace InfluxdbManager.Core;

internal static class ManagementSmoke
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => run(request,token);
    }
    internal static async Task VerifyAsync()
    {
        var profile = new ConnectionProfile("m", "https://example.invalid/proxy", UseToken: true);
        const string secret = "fixture-token";
        var advanced = ManagementCommand.CreateRetentionPolicy("库", "policy", "30d", 1, "1h", true);
        var cmd = ManagementCommand.DropRetentionPolicy("库", "policy");
        Require(advanced.Sql == "CREATE RETENTION POLICY \"policy\" ON \"库\" DURATION 30d REPLICATION 1 SHARD DURATION 1h DEFAULT", "Wrong RP syntax");
        Require(ManagementCommand.AlterRetentionPolicy("db","rp","INF",1).Sql ==
            "ALTER RETENTION POLICY \"rp\" ON \"db\" DURATION INF REPLICATION 1", "Wrong ALTER syntax");
        Require(ManagementCommand.DropMeasurementSeries("db","m").Sql == "DROP SERIES FROM \"m\"", "Broad series drop");
        foreach (string bad in new[] { "1d;DROP DATABASE db", "1d --", "", "2 d", "1.5h", "INF;DROP", "999999999999w", "0h", "\n" })
        {
            try { _ = ManagementCommand.CreateRetentionPolicy("db","rp",bad,1); throw new Exception("Invalid duration accepted"); }
            catch (ArgumentException) { }
        }
        try { _ = ManagementCommand.DropMeasurementSeries("db",""); throw new Exception("Unfiltered series drop"); }
        catch (ArgumentException) { }
        foreach (string bad in new[] { "m WHERE x", "a,b", "m;DROP DATABASE db", "a\"b", "a\\b", "/all/" })
        {
            try { _ = ManagementCommand.DropMeasurementSeries("db",bad); throw new Exception("Ambiguous target allowed."); }
            catch (ArgumentException) { }
        }
        int requests = 0;
        using var client = new InfluxHttpClient(profile, secret, false, null, new Handler(async (request, token) =>
        {
            requests++;
            Require(request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/proxy/query" &&
                request.RequestUri.Query == "" && request.Headers.Authorization?.Scheme == "Bearer" &&
                request.Headers.Authorization.Parameter == secret, "Management method/path/auth not isolated");
            var body = await request.Content!.ReadAsStringAsync(token);
            var decoded = Uri.UnescapeDataString(body.Replace("+"," "));
            Require(decoded == "q=" + cmd.Sql + "&db=库", "Management body target wrong");
            return Json("""{"results":[{"statement_id":0}]}""");
        }));
        await client.ExecuteManagementAsync(cmd);
        Require(requests == 1, "Unexpected retry");
        using var mini = new InfluxHttpClient(profile with { MiniInflux = true }, secret, false, null, new Handler((_,_) => throw new Exception("Unsupported MiniInflux change sent.")));
        try { await mini.ExecuteManagementAsync(advanced); throw new Exception("Unsupported options allowed."); }
        catch (InfluxClientException ex) { Require(ex.Failure == InfluxFailure.Unsupported, "Wrong unsupported failure."); }
        using var unknown = new InfluxHttpClient(profile,secret,false,null,new Handler((request,_) =>
        {
            Require(request.Method == HttpMethod.Get,"Unsupported options sent despite missing shard field.");
            return Task.FromResult(Json("""{"results":[{"series":[{"columns":["name","duration","replicaN","default"],"values":[["p","30d",1,true]]}]}]}"""));
        }));
        try { await unknown.ExecuteManagementAsync(advanced); throw new Exception("Unknown backend extended options allowed."); }
        catch (InfluxClientException ex) { Require(ex.Failure == InfluxFailure.Unsupported, "Wrong metadata-derived unsupported failure."); }
        using var deniedScope = new InfluxHttpClient(profile with { Database = "库" }, secret, false, null, new Handler((_,_) =>
            throw new Exception("Out-of-scope request sent")));
        foreach (var denied in new[] { ManagementCommand.DropDatabase("库"), ManagementCommand.DropRetentionPolicy("other","rp") })
        {
            try { await deniedScope.ExecuteManagementAsync(denied); throw new Exception("Scope bypass"); }
            catch (InvalidOperationException) { }
        }
        foreach (var (json, expected) in new[] {
            ("""{"results":[{"error":"fixture-token"}]}""", InfluxFailure.ServerError),
            ("""{"error":"fixture-token"}""", InfluxFailure.ServerError),
            ("""{"results":[]}""", InfluxFailure.InvalidResponse),
            ("""{"results":[{},{}]}""", InfluxFailure.InvalidResponse),
            ("""{"results":[{"statement_id":1}]}""", InfluxFailure.InvalidResponse) })
        {
            using var rejected = new InfluxHttpClient(profile,secret,false,null,new Handler((_,_) => Task.FromResult(Json(json))));
            try { await rejected.ExecuteManagementAsync(cmd); throw new Exception("Invalid mutation success"); }
            catch (InfluxClientException ex) { Require(ex.Failure == expected && !ex.ToString().Contains(secret), "Failure not redacted/classified"); }
        }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await client.ExecuteManagementAsync(cmd,cancelled.Token); throw new Exception("Pre-cancel ignored"); }
        catch (OperationCanceledException) { Require(requests == 1, "Cancelled mutation sent"); }
        try { using var insecure = new InfluxHttpClient(profile with { Address = "http://example.invalid" }, secret); throw new Exception("Token leaked over HTTP"); }
        catch (ArgumentException) { }
        Require(ConnectionProfile.Deserialize(ConnectionProfile.Serialize(profile)) == profile, "Token mode round trip failed");
    }
    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8,"application/json") };
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
