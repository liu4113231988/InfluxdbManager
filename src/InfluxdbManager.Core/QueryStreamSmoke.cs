using System.Net;
using System.Text;

namespace InfluxdbManager.Core;

internal static class QueryStreamSmoke
{
    internal static async Task VerifyAsync()
    {
        foreach (var (query, scoped) in new (string,bool)[]
        {
            ("SELECT * FROM m", true),
            (RetentionQuery.Create("rp2","measurement"),true),
            (RetentionQuery.Create("历史","测量",100000),true),
            ("SELECT mean(v)/2.0 FROM /sensor.*/ WHERE site =~ /a;z/;", true),
            ("SELECT \"into\" FROM \"db.name\" WHERE \"tag\"='DROP;DATABASE'", true),
            ("SELECT * FROM \"db\".\"rp\".\"m\"", false),
            ("SHOW DATABASES", false)
        }) ReadOnlyInfluxQl.Validate(query, scoped);
        foreach (var (query, scoped) in new (string,bool)[]
        {
            ("SELECT * INTO other FROM m", false), ("SELECT * FROM m; DROP MEASUREMENT m", false),
            ("SELECT * FROM m; SELECT * FROM m", false), ("DROP DATABASE x", false),
            ("SELECT * FROM x -- comment\n; DROP DATABASE x", false), ("SELECT * FROM x /* comment */", false),
            ("SELECT * FROM \"other\"..m", true), ("SELECT * FROM other.rp.m", true),
            ("SELECT * FROM \"other\".\"rp\".\"m\" ORDER BY time DESC LIMIT 200",true),
            ("SELECT * FROM \"rp\".\"m\" ORDER BY time DESC LIMIT 100001",true),
            ("SELECT * FROM \"rp\".\"m\" WHERE x=1 ORDER BY time DESC LIMIT 200",true),
            (RetentionQuery.Create("rp","m")+"; DROP MEASUREMENT m",true),
            ("SELECT * FROM (SELECT * FROM other.rp.m)", true), ("SHOW DATABASES", true),
            ("SELECT * FROM \"bad", false), ("SELECT * FROM m WHERE x =~ /unterminated", false),
            ("SELECT * FROM m WHERE x='bad\\q'", false), ("SELECT * FROM m\0", false)
        })
        {
            try { ReadOnlyInfluxQl.Validate(query, scoped); throw new Exception("Unsafe query admitted."); }
            catch (ArgumentException) { }
        }

        const string first = """{"results":[{"statement_id":0,"series":[{"name":"m","tags":{"site":"a"},"columns":["time","value","value","optional"],"values":[["t",9223372036854775807,"{brace} \"quoted\"",null]],"partial":true}]}]}""";
        const string second = """{"results":[{"statement_id":0,"series":[{"name":"m","tags":{"site":"a"},"columns":["time","value"],"values":[["u",2]]},{"name":"m","tags":{"site":"b"},"columns":["time","value"],"values":[["v",3]]}]}]}""";
        using var client = Client(first + "\r\n" + second, verifyRequest: true);
        var chunks = new List<QueryStreamChunk>();
        await foreach (var chunk in client.ExecuteReadOnlyAsync("fixture", "SELECT * FROM m")) chunks.Add(chunk);
        Require(chunks.Count == 3 && chunks[0].Partial && !chunks[2].Partial, "Chunk count/partial flag");
        Require(chunks[0].Tags.Single().Value == "a" && chunks[2].Tags.Single().Value == "b", "Series tags changed.");
        Require(chunks[0].Page.Columns[1] == chunks[0].Page.Columns[2] &&
            chunks[0].Page.GetValue(0,1).Value == "9223372036854775807" &&
            chunks[0].Page.GetValue(0,2).Value == "{brace} \"quoted\"" &&
            chunks[0].Page.GetValue(0,3).Kind == ResultValueKind.Null, "Typed values changed.");
        await ExpectFailure(first, InfluxFailure.InvalidResponse); // incomplete partial stream
        await ExpectFailure(second + "{", InfluxFailure.InvalidResponse); // truncated JSON after good pages
        await ExpectFailure(second + """{"results":[{"error":"private-secret"}]}""", InfluxFailure.ServerError);
        await ExpectFailure("""{"results":[{"statement_id":"wrong"}]}""", InfluxFailure.InvalidResponse);
        await ExpectFailure("{\"padding\":\"" + new string('x', InfluxQueryStream.MaxEnvelopeBytes) + "\"}", InfluxFailure.ResponseTooLarge);
        using var empty = Client("""{"results":[{"statement_id":0}]}""");
        await foreach (var chunk in empty.ExecuteReadOnlyAsync("fixture", "SELECT * FROM m"))
            Require(chunk.Page.RowCount == 0, "Empty result.");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            await foreach (var _ in client.ExecuteReadOnlyAsync("fixture", "SELECT * FROM m", cancel.Token)) { }
            throw new Exception("Cancellation ignored.");
        }
        catch (OperationCanceledException) { }

        using var midCancel = new CancellationTokenSource();
        var slowBody = new BlockingAfterFirstStream(Encoding.UTF8.GetBytes(second));
        using (var slow = new InfluxHttpClient(new("fixture","https://example.invalid/api","fixture"), null, false,
                   TimeSpan.FromSeconds(5), new BodyHandler(slowBody)))
        {
            await using (var e = slow.ExecuteReadOnlyAsync("fixture", "SELECT * FROM m", midCancel.Token).GetAsyncEnumerator())
            {
                Require(await e.MoveNextAsync() && await e.MoveNextAsync(), "Initial streaming pages missing.");
                var waiting = e.MoveNextAsync().AsTask();
                midCancel.Cancel();
                try { await waiting; throw new Exception("Mid-stream cancellation ignored."); }
                catch (OperationCanceledException ex) { Require(ex.CancellationToken == midCancel.Token, "Cancellation token changed."); }
            }
            Require(slowBody.Disposed, "Cancelled response was not released.");
        }

        // Validate bounded streaming with many independent envelopes without accumulating pages.
        const string envelope = """{"results":[{"series":[{"name":"m","columns":["v"],"values":[[1]]}]}]}""";
        using var many = Client(string.Concat(Enumerable.Repeat(envelope + "\n", 1000)), fragment: 23);
        int count = 0;
        await foreach (var c in many.ExecuteReadOnlyAsync("fixture", "SELECT * FROM m")) count += c.Page.RowCount;
        Require(count == 1000, "Repeated envelopes lost.");
    }

    private static async Task ExpectFailure(string body, InfluxFailure failure)
    {
        using var client = Client(body, fragment: 8192);
        try
        {
            await foreach (var _ in client.ExecuteReadOnlyAsync("fixture", "SELECT * FROM m")) { }
            throw new Exception("Bad response accepted.");
        }
        catch (InfluxClientException ex)
        {
            Require(ex.Failure == failure && !ex.ToString().Contains("private-secret"), "Wrong error or secret leaked.");
        }
    }

    private static InfluxHttpClient Client(string text, bool verifyRequest = false, int fragment = 7) =>
        new(new("fixture", "https://example.invalid/api", "fixture"), null, false, null,
            new Handler(text, verifyRequest, fragment));

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private sealed class Handler(string text, bool verify, int fragment) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (verify)
                Require(request.Method == HttpMethod.Get &&
                    Uri.UnescapeDataString(request.RequestUri!.PathAndQuery) == "/api/query?db=fixture&chunked=true&chunk_size=200&q=SELECT * FROM m",
                    "Wrong stream route, scope or HTTP method.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StreamContent(new FragmentedStream(Encoding.UTF8.GetBytes(text), fragment)) });
        }
    }

    private sealed class BodyHandler(Stream stream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
    }

    private sealed class BlockingAfterFirstStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal bool Disposed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position >= Length) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return await base.ReadAsync(buffer, token);
        }

        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private sealed class FragmentedStream(byte[] bytes, int fragment) : MemoryStream(bytes, writable: false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, fragment)], cancellationToken);
    }
}
