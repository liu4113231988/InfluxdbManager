using System.Net;
using System.Net.Sockets;
using System.Text;

namespace InfluxdbManager.Core;

// This deterministic fixture is linked into both the managed and native executable smoke paths.
internal static class InfluxHttpSmoke
{
    public static async Task VerifyAsync()
    {
        const string secret = "test-only-password";
        var profile = new ConnectionProfile("测试", "https://example.invalid/proxy", null, "reader");
        var handler = new FakeHandler((request, _) =>
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Missing URI.");
            if (uri.Host != "example.invalid" || uri.Query.Contains(secret, StringComparison.Ordinal) ||
                request.Method != HttpMethod.Get ||
                request.Headers.Authorization?.Scheme != "Basic" ||
                request.Headers.Authorization.Parameter != Convert.ToBase64String(Encoding.UTF8.GetBytes("reader:" + secret)))
                throw new InvalidOperationException("Request routing or authentication failure.");
            if (uri.AbsolutePath == "/proxy/ping")
            {
                var response = new HttpResponseMessage(HttpStatusCode.NoContent);
                response.Headers.Add("X-Influxdb-Version", "1.12.3");
                return Task.FromResult(response);
            }
            if (uri.AbsolutePath != "/proxy/query" || Uri.UnescapeDataString(uri.Query) != "?q=SHOW DATABASES")
                throw new InvalidOperationException("Reverse proxy path or query failed.");
            return Task.FromResult(JsonResponse("""{"results":[{"series":[{"columns":["name"],"values":[["中文"],["db"],["db"]]}]}]}"""));
        });
        using (var client = new InfluxHttpClient(profile, secret, false, null, handler))
        {
            var ping = await client.PingAsync();
            Require(ping.Version == "1.12.3" && ping.Latency >= TimeSpan.Zero, "Ping version/latency");
            var names = await client.ListDatabasesAsync();
            Require(names.SequenceEqual(new[] { "中文", "db" }), "Names, Unicode and duplicate handling");
        }
        Require(handler.IsDisposed, "Handler ownership");

        using (var scoped = new InfluxHttpClient(profile with { Database = "metrics" }, secret, false, null,
                   new FakeHandler((_, _) => throw new InvalidOperationException("Scoped profile enumerated databases."))))
        {
            try { await scoped.ListDatabasesAsync(); throw new Exception("Scoped enumeration allowed."); }
            catch (InvalidOperationException) { }
        }

        using (var scoped = new InfluxHttpClient(profile with { Database = "库 &?" }, secret, false, null,
                   new FakeHandler((request, _) =>
                   {
                       Require(request.RequestUri!.Query.StartsWith("?db=" + Uri.EscapeDataString("库 &?") +
                           "&q=", StringComparison.Ordinal), "Scoped metadata query database");
                       Require(Uri.UnescapeDataString(request.RequestUri.Query).EndsWith("SHOW MEASUREMENTS LIMIT 1"), "Scoped metadata query");
                       return Task.FromResult(JsonResponse("""{"results":[{}]}"""));
                   })))
            Require((await scoped.ProbeConfiguredDatabaseAsync()).Count == 0, "Empty scoped database");

        using (var preview = new InfluxHttpClient(profile with { Database = "db" }, secret, false, null,
                   new FakeHandler((request, _) =>
                   {
                       Require(Uri.UnescapeDataString(request.RequestUri!.Query) ==
                           "?db=db&q=SELECT * FROM \"a;DROP DATABASE db\" ORDER BY time DESC LIMIT 2", "Generated preview query is not safely quoted.");
                       return Task.FromResult(JsonResponse("""{"results":[{"series":[{"columns":["time","value","null","missing"],"values":[["2026-01-01T00:00:00Z",9223372036854775807,null]]}]}]}"""));
                   })))
        {
            var page = await preview.ReadMeasurementPreviewAsync("db", "a;DROP DATABASE db", 2);
            Require(page.RowCount == 1 && page.GetValue(0, 1).Value == "9223372036854775807" &&
                page.GetValue(0, 2).Kind == ResultValueKind.Null && page.GetValue(0, 3).Kind == ResultValueKind.Missing, "Typed result preview");
            try { await preview.ReadMeasurementPreviewAsync("db", "a\".other"); throw new Exception("Ambiguous scoped identifier allowed."); }
            catch (ArgumentException) { }
            try { await preview.ReadMeasurementPreviewAsync("other", "x"); throw new Exception("Cross-database preview allowed."); }
            catch (InvalidOperationException) { }
        }
        var insecure = new FakeHandler((_, _) => throw new InvalidOperationException("Unexpected HTTP request."));
        try
        {
            using var rejected = new InfluxHttpClient(profile with { Address = "http://example.invalid" }, secret, false, null, insecure);
            throw new Exception("Plaintext authentication was allowed without opt-in.");
        }
        catch (ArgumentException) { Require(insecure.IsDisposed, "Rejected handler disposal"); }

        await VerifyFailure(profile, secret, JsonResponse("""{"error":"test-only-password"}"""), InfluxFailure.ServerError);
        await VerifyFailure(profile, secret, JsonResponse("""{"results":[{"error":"test-only-password"}]}"""), InfluxFailure.ServerError);
        await VerifyFailure(profile, secret, JsonResponse("""{"results":[{"series":[{"columns":["name"],"values":[[5]]}]}]}"""), InfluxFailure.InvalidResponse);
        await VerifyFailure(profile, secret, JsonResponse("""{"results":[{"series":[{"columns":["wrong"],"values":[["db"]]}]}]}"""), InfluxFailure.InvalidResponse);
        await VerifyFailure(profile, secret, JsonResponse("{"), InfluxFailure.InvalidResponse);
        await VerifyFailure(profile, secret, new HttpResponseMessage(HttpStatusCode.Unauthorized), InfluxFailure.HttpStatus);
        await VerifyFailure(profile, secret, new HttpResponseMessage(HttpStatusCode.Redirect), InfluxFailure.HttpStatus);
        await VerifyFailure(profile, secret, JsonResponse(new string('x', 2 * 1024 * 1024 + 1)), InfluxFailure.ResponseTooLarge);
        using (var empty = new InfluxHttpClient(profile, secret, false, null,
                   new FakeHandler((_, _) => Task.FromResult(JsonResponse("""{"results":[{}]}""")))))
            Require((await empty.ListDatabasesAsync()).Count == 0, "Empty database list");

        using (var network = new InfluxHttpClient(profile, secret, false, null,
                   new FakeHandler((_, _) => throw new HttpRequestException(secret))))
        {
            try { await network.PingAsync(); throw new Exception("Network failure swallowed."); }
            catch (InfluxClientException ex) { Require(ex.Failure == InfluxFailure.Network && !ex.ToString().Contains(secret), "Network error redaction"); }
        }

        using var slow = new InfluxHttpClient(profile, secret, false, TimeSpan.FromMilliseconds(50),
            new FakeHandler(async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("Cancellation was not observed.");
            }));
        try { await slow.PingAsync(); throw new Exception("Timeout not enforced."); }
        catch (InfluxClientException ex) { Require(ex.Failure == InfluxFailure.Timeout, "Timeout reason"); }

        await VerifyLoopbackAsync();

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await slow.PingAsync(cancel.Token); throw new Exception("Cancellation not enforced."); }
        catch (OperationCanceledException ex) { Require(ex.CancellationToken == cancel.Token, "Caller cancellation"); }
    }

    private static async Task VerifyLoopbackAsync()
    {
        // Disposable loopback-only HTTP fixture; never contacts a real database or external system.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = ServeLoopbackAsync(listener, stop.Token);
            using var client = new InfluxHttpClient(
                new ConnectionProfile("loopback", $"http://127.0.0.1:{port}/prefix", UserName: "local"),
                "fixture", allowInsecureHttpAuthentication: true, timeout: TimeSpan.FromSeconds(5));
            try
            {
                var ping = await client.PingAsync(stop.Token);
                Require(ping.Version == "1.12.3", "Loopback ping");
                var list = await client.ListDatabasesAsync(stop.Token);
                Require(list.SequenceEqual(new[] { "metrics" }), "Loopback database list");
                try { await client.PingAsync(stop.Token); throw new Exception("Redirect followed."); }
                catch (InfluxClientException ex)
                {
                    Require(ex.Failure == InfluxFailure.HttpStatus && ex.StatusCode == HttpStatusCode.Redirect,
                        "Production handler refuses redirects");
                }
                await server;
            }
            finally
            {
                stop.Cancel();
                try { await server; }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeLoopbackAsync(TcpListener listener, CancellationToken token)
    {
        for (var i = 0; i < 3; i++)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var first = await reader.ReadLineAsync(token);
            var auth = false;
            for (var line = await reader.ReadLineAsync(token); !string.IsNullOrEmpty(line); line = await reader.ReadLineAsync(token))
                if (line.Equals("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("local:fixture")),
                    StringComparison.OrdinalIgnoreCase)) auth = true;
            Require(auth, "Real HTTP Basic header");
            Require(first is not null && first.StartsWith("GET /prefix/", StringComparison.Ordinal), "Real request prefix");
            string response;
            if (i == 1)
            {
                Require(Uri.UnescapeDataString(first!).StartsWith("GET /prefix/query?q=SHOW DATABASES ", StringComparison.Ordinal),
                    "Real metadata query");
                const string json = """{"results":[{"series":[{"columns":["name"],"values":[["metrics"]]}]}]}""";
                response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}";
            }
            else
            {
                Require(first!.StartsWith("GET /prefix/ping ", StringComparison.Ordinal), "Real ping route");
                response = i == 0
                    ? "HTTP/1.1 204 No Content\r\nX-Influxdb-Version: 1.12.3\r\nConnection: close\r\n\r\n"
                    : "HTTP/1.1 302 Found\r\nLocation: /not-authorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            }
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), token);
        }
    }

    private static async Task VerifyFailure(ConnectionProfile profile, string secret, HttpResponseMessage response, InfluxFailure expected)
    {
        using var client = new InfluxHttpClient(profile, secret, false, null,
            new FakeHandler((_, _) => Task.FromResult(response)));
        try { await client.ListDatabasesAsync(); throw new Exception("Invalid response accepted."); }
        catch (InfluxClientException ex) { Require(ex.Failure == expected && !ex.ToString().Contains(secret), $"Failure {expected}"); }
    }

    private static HttpResponseMessage JsonResponse(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json")
    };

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("HTTP smoke failed: " + description);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        internal bool IsDisposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
