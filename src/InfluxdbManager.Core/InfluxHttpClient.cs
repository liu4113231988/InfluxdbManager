using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace InfluxdbManager.Core;

public sealed record InfluxPingResult(string? Version, TimeSpan Latency);

public enum InfluxFailure
{
    HttpStatus, Network, Timeout, ServerError, InvalidResponse, ResponseTooLarge, Unsupported, TargetMissing, TargetExists, AmbiguousTarget
}

/// <summary>Safe diagnostic: deliberately excludes URLs, credentials and untrusted response text.</summary>
public sealed class InfluxClientException(InfluxFailure failure, string message, HttpStatusCode? statusCode = null)
    : Exception(message)
{
    public InfluxFailure Failure { get; } = failure;
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

/// <summary>One reusable client per connection. No global certificate or authentication state.</summary>
public sealed partial class InfluxHttpClient : IDisposable
{
    private const int MetadataLimit = 2 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly TimeSpan _timeout;
    private readonly string? _database;
    private readonly bool _miniInflux;
    private readonly string? _currentUser;

    public InfluxHttpClient(ConnectionProfile profile, string? password = null,
        bool allowInsecureHttpAuthentication = false, TimeSpan? timeout = null)
        : this(profile, password, allowInsecureHttpAuthentication, timeout, CreateHandler()) { }

    internal InfluxHttpClient(ConnectionProfile profile, string? password,
        bool allowInsecureHttpAuthentication, TimeSpan? timeout, HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        try
        {
            var endpoint = profile.ValidateEndpoint();
            // Relative operations must preserve any reverse-proxy directory.
            _baseUri = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + '/', UriKind.Absolute);
            _database = string.IsNullOrWhiteSpace(profile.Database) ? null : profile.Database;
            _miniInflux = profile.MiniInflux;
            _currentUser = profile.UserName;
            _timeout = timeout ?? TimeSpan.FromSeconds(15);
            if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(2))
                throw new ArgumentOutOfRangeException(nameof(timeout), "Metadata timeout must be > 0 and <= 2 minutes.");

            if (profile.UseToken)
            {
                if (string.IsNullOrEmpty(password) || password.Length > 4096 || password.Any(c => c < 33 || c > 126))
                    throw new ArgumentException("A valid token is required.");
                if (endpoint.Scheme != Uri.UriSchemeHttps && !allowInsecureHttpAuthentication)
                    throw new ArgumentException("Authentication over HTTP requires explicit opt-in. Prefer HTTPS.");
                _authorization = new AuthenticationHeaderValue("Bearer", password);
            }
            else if (string.IsNullOrEmpty(profile.UserName))
            {
                if (!string.IsNullOrEmpty(password))
                    throw new ArgumentException("A username is required when supplying a password.");
            }
            else
            {
                if (profile.UserName.Contains(':') || profile.UserName.Any(char.IsControl) ||
                    (password?.Any(char.IsControl) ?? false))
                    throw new ArgumentException("Invalid Basic authentication credentials.");
                if (endpoint.Scheme != Uri.UriSchemeHttps && !allowInsecureHttpAuthentication)
                    throw new ArgumentException("Authentication over HTTP requires explicit opt-in. Prefer HTTPS.");
                _authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(profile.UserName + ":" + (password ?? ""))));
            }

            _http = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }
        catch
        {
            handler.Dispose();
            throw;
        }
    }

    private static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10)
        // Default TLS certificate verification is intentionally retained.
    };

    public Task<InfluxPingResult> PingAsync(CancellationToken cancellationToken = default) =>
        SendAsync("ping", (response, started, token) =>
        {
            token.ThrowIfCancellationRequested();
            string? version = response.Headers.TryGetValues("X-Influxdb-Version", out var versions)
                ? versions.FirstOrDefault() : null;
            if (version?.Length > 128 || version?.Any(char.IsControl) == true)
                version = null;
            return Task.FromResult(new InfluxPingResult(version, Stopwatch.GetElapsedTime(started)));
        }, cancellationToken);

    /// <summary>
    /// Fetch databases only for an unrestricted profile. For a configured database,
    /// do not enumerate broader server metadata; verification is a separate operation.
    /// </summary>
    public Task<IReadOnlyList<string>> ListDatabasesAsync(CancellationToken cancellationToken = default)
    {
        if (_database is not null)
            throw new InvalidOperationException("Database enumeration is not available for a database-scoped profile.");
        return SendAsync("query?q=" + Uri.EscapeDataString("SHOW DATABASES"), ParseDatabasesAsync, cancellationToken);
    }

    /// <summary>Test metadata access to exactly the configured database, without enumerating other databases.</summary>
    public Task<IReadOnlyList<string>> ProbeConfiguredDatabaseAsync(CancellationToken cancellationToken = default)
    {
        if (_database is null)
            throw new InvalidOperationException("No database is configured.");
        return SendAsync("query?db=" + Uri.EscapeDataString(_database) +
            "&q=" + Uri.EscapeDataString("SHOW MEASUREMENTS LIMIT 1"), ParseDatabasesAsync, cancellationToken);
    }

    public Task<IReadOnlyList<string>> ListMeasurementsAsync(string database, CancellationToken token = default) =>
        ListMeasurementsPageAsync(database, 0, token);

    public Task<IReadOnlyList<string>> ListMeasurementsPageAsync(string database, int offset, CancellationToken token = default)
    {
        ValidateDatabase(database);
        if (offset is < 0 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(offset));
        string query = "SHOW MEASUREMENTS LIMIT 200" + (offset == 0 ? "" : " OFFSET " +
            offset.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return SendAsync("query?db=" + Uri.EscapeDataString(database) + "&q=" +
            Uri.EscapeDataString(query), ParseDatabasesAsync, token);
    }

    // User input is a literal substring, never a raw regex or SQL fragment.
    // Both supported engines accept inline case folding and escaped regex
    // punctuation in slash-delimited SHOW MEASUREMENTS filters.
    private const string SearchRegexPunctuation=".^$|?*+()[]{} /";
    public static bool IsMeasurementSearchTermSupported(string term)=>
        !string.IsNullOrWhiteSpace(term)&&term.Length<=128&&term.All(c=>char.IsLetterOrDigit(c)||
            c is '_' or '-' or ':' or '@' || SearchRegexPunctuation.Contains(c));

    public async Task<IReadOnlyList<string>> SearchMeasurementsPageAsync(string database,string term,int offset=0,CancellationToken token=default)
    {
        ValidateDatabase(database);
        if(!IsMeasurementSearchTermSupported(term))throw new ArgumentException("Unsupported literal measurement search.");
        string pattern=string.Concat(term.Select(c=>c!=' '&&SearchRegexPunctuation.Contains(c)?"\\"+c:c.ToString()));
        string query="SHOW MEASUREMENTS WITH MEASUREMENT =~ /(?i)"+pattern+"/"+MetadataPageSuffix(offset);
        var names=await SendAsync("query?db="+Uri.EscapeDataString(database)+"&q="+Uri.EscapeDataString(query),
            ParseDatabasesAsync,token).ConfigureAwait(false);
        if(names.Count>200||names.Any(n=>!n.Contains(term,StringComparison.OrdinalIgnoreCase)))
            throw new InfluxClientException(InfluxFailure.Unsupported,"Server did not honor literal measurement search.");
        return names;
    }

    // The database is provided independently from the query. Identifiers are escaped once,
    // never interpolated as executable syntax. SHOW inspection is scoped to one database.
    public Task<QueryResultPage> ListRetentionPoliciesAsync(string database, CancellationToken token = default) =>
        MetadataAsync(database, "SHOW RETENTION POLICIES ON " + QuoteIdentifier(database), token);

    public Task<QueryResultPage> ListFieldKeysAsync(string database, string measurement, CancellationToken token = default) =>
        ListFieldKeysPageAsync(database,measurement,0,token);

    public Task<QueryResultPage> ListFieldKeysPageAsync(string database,string measurement,int offset,CancellationToken token=default)
    {
        string suffix=MetadataPageSuffix(offset);
        // MiniInflux 0.11.0 ignores LIMIT/OFFSET on SHOW FIELD KEYS (verified on a
        // real instance). Apply the window locally, retaining the 8 MiB response cap.
        return MetadataAsync(database,"SHOW FIELD KEYS FROM "+QuoteIdentifier(measurement)+
            (_miniInflux?"":suffix),token,_miniInflux?offset:null);
    }

    public Task<QueryResultPage> ListTagKeysAsync(string database, string measurement, CancellationToken token = default) =>
        ListTagKeysPageAsync(database,measurement,0,token);

    public Task<QueryResultPage> ListTagKeysPageAsync(string database,string measurement,int offset,CancellationToken token=default) =>
        MetadataAsync(database,"SHOW TAG KEYS FROM "+QuoteIdentifier(measurement)+MetadataPageSuffix(offset),token);

    public Task<QueryResultPage> ListSeriesAsync(string database, string measurement, CancellationToken token = default) =>
        ListMeasurementSeriesPageAsync(database,measurement,0,token);

    public Task<QueryResultPage> ListMeasurementSeriesPageAsync(string database,string measurement,int offset,CancellationToken token=default) =>
        MetadataAsync(database,"SHOW SERIES FROM "+QuoteIdentifier(measurement)+MetadataPageSuffix(offset),token);

    private static string MetadataPageSuffix(int offset)
    {
        if(offset is <0 or >1_000_000)throw new ArgumentOutOfRangeException(nameof(offset));
        return " LIMIT 200"+(offset==0?"":" OFFSET "+offset.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Database-wide read-only Series browsing. This API cannot construct a deletion.</summary>
    public Task<QueryResultPage> ListDatabaseSeriesPageAsync(string database,int offset=0,CancellationToken token=default)
    {
        if(offset is <0 or >1_000_000) throw new ArgumentOutOfRangeException(nameof(offset));
        return MetadataAsync(database,"SHOW SERIES LIMIT 200"+(offset==0?"":" OFFSET "+
            offset.ToString(System.Globalization.CultureInfo.InvariantCulture)),token);
    }

    public Task<QueryResultPage> ListSeriesPageAsync(SeriesSelection selection,int offset=0,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if(offset is <0 or >1_000_000) throw new ArgumentOutOfRangeException(nameof(offset));
        return MetadataAsync(selection.Database,"SHOW SERIES"+selection.FromWhere+" LIMIT 200"+
            (offset==0?"":" OFFSET "+offset.ToString(System.Globalization.CultureInfo.InvariantCulture)),token);
    }

    public const int SeriesBrowseLimit=100_000;
    public const int SeriesBrowseMaxOffset=1_000_000;
    private const int SeriesBatchLimit=5_000;
    public sealed record SeriesBrowseWindow(int Offset,IReadOnlyList<string> Keys,bool HasMore);

    /// <summary>Bounded, read-only multi-request snapshot. LIMIT/OFFSET are scoped to
    /// a single measurement/filter or database; a changing server catalogue may
    /// change between requests. Never use this window as a destructive target.</summary>
    public async Task<SeriesBrowseWindow> BrowseSeriesAsync(string database,SeriesSelection? selection=null,int offset=0,CancellationToken token=default)
    {
        ValidateDatabase(database);
        if(selection is not null&&selection.Database!=database)throw new ArgumentException("Series database mismatch.");
        if(offset is <0 or >SeriesBrowseMaxOffset)throw new ArgumentOutOfRangeException(nameof(offset));
        var keys=new List<string>();var seen=new HashSet<string>(StringComparer.Ordinal);
        long chars=0;const long maxChars=16L*1024*1024;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        int batchSize=SeriesBatchLimit;
        while(true)
        {
            int at=offset+keys.Count;
            if(at>SeriesBrowseMaxOffset)return new(offset,keys.AsReadOnly(),true);
            // At the exact item limit, probe one additional key instead of
            // assuming that another window exists. Do not retain that key;
            // the next window must start at the same offset if it is needed.
            int limit=Math.Min(batchSize,Math.Max(1,SeriesBrowseLimit-keys.Count));
            string sql="SHOW SERIES"+(selection?.FromWhere??"")+" LIMIT "+limit.ToString(System.Globalization.CultureInfo.InvariantCulture)+
                (at==0?"":" OFFSET "+at.ToString(System.Globalization.CultureInfo.InvariantCulture));
            IReadOnlyList<QueryStreamChunk> chunks;
            try{chunks=await ReadMetadataChunksAsync(database,sql,budget.Token).ConfigureAwait(false);}
            catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.ResponseTooLarge&&limit>1)
            {batchSize=Math.Max(1,limit/2);continue;}
            int count=0;
            foreach(var chunk in chunks)
            {
                var page=chunk.Page;
                if(chunk.StatementId!=0||chunk.Partial||chunk.Tags.Count!=0)throw Invalid();
                if(page.RowCount==0)continue;
                if(page.Columns.Count!=1||page.Columns[0]!="key")throw Invalid();
                for(int r=0;r<page.RowCount;r++)
                {
                    budget.Token.ThrowIfCancellationRequested();
                    var item=page.GetValue(r,0);
                    if(++count>limit||item.Kind!=ResultValueKind.String||string.IsNullOrEmpty(item.Value)||!seen.Add(item.Value))throw Invalid();
                    if(keys.Count==SeriesBrowseLimit||chars+item.Value.Length>maxChars)
                    {
                        if(keys.Count==0)throw TooLarge();
                        return new(offset,keys.AsReadOnly(),true);
                    }
                    chars+=item.Value.Length;keys.Add(item.Value);
                }
            }
            if(count<limit)return new(offset,keys.AsReadOnly(),false);
        }
    }

    public async Task<IReadOnlyList<ContinuousQueryInfo>> ListContinuousQueriesAsync(string database,CancellationToken token=default)
    {
        ValidateDatabase(database);
        // InfluxDB's SHOW CONTINUOUS QUERIES enumerates server databases. Do not issue it for a restricted profile.
        if(_database is not null) throw new InvalidOperationException("CQ discovery requires an unrestricted profile.");
        var chunks=await ReadMetadataChunksAsync(null,"SHOW CONTINUOUS QUERIES",token).ConfigureAwait(false);
        var result=new List<ContinuousQueryInfo>();
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var chunk in chunks)
        {
            var page=chunk.Page;
            int name=Array.IndexOf(page.Columns.ToArray(),"name"), query=Array.IndexOf(page.Columns.ToArray(),"query");
            int db=Array.IndexOf(page.Columns.ToArray(),"database");
            if(page.RowCount==0) continue;
            if(name<0 || query<0 || chunk.Partial || page.Columns.Distinct(StringComparer.Ordinal).Count()!=page.Columns.Count) throw Invalid();
            string? Value(int row,string column)
            { int col=Array.IndexOf(page.Columns.ToArray(),column); return col<0?null:page.GetValue(row,col).Value; }
            for(int r=0;r<page.RowCount;r++)
            {
                var owner=db<0?chunk.SeriesName:page.GetValue(r,db).Value;
                if(owner is null || db>=0 && page.GetValue(r,db).Kind!=ResultValueKind.String) throw Invalid();
                if(owner!=database) continue;
                var cqName=page.GetValue(r,name).Value;
                var sql=page.GetValue(r,query).Value;
                if(page.GetValue(r,name).Kind!=ResultValueKind.String||page.GetValue(r,query).Kind!=ResultValueKind.String||
                    string.IsNullOrEmpty(cqName)||string.IsNullOrEmpty(sql)||!names.Add(cqName)) throw Invalid();
                if(result.Count>=1000) throw TooLarge();
                result.Add(new(database,cqName,sql,Value(r,"every"),Value(r,"for"),Value(r,"lastRun")));
            }
        }
        return result.AsReadOnly();
    }

    public async Task<IReadOnlyList<QueryStreamChunk>> PreviewRollupAsync(RollupDefinition rollup,DateTimeOffset start,DateTimeOffset end,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(rollup);
        ValidateDatabase(rollup.Database);
        string query=rollup.Backfill(start,end,true);
        var chunks=await ReadMetadataChunksAsync(rollup.Database,query,token).ConfigureAwait(false);
        if(chunks.Count>20 || chunks.Sum(c=>c.Page.RowCount)>200) throw TooLarge();
        if(chunks.Any(c=>c.Partial))throw Invalid();
        // Some parsers may omit projections. Refuse a preview if the observed
        // non-empty result does not contain every requested output exactly once.
        foreach(var chunk in chunks.Where(c=>c.Page.RowCount>0))
        {
            var columns=chunk.Page.Columns;
            if(columns.Count!=rollup.Fields.Count+1||columns.Count(c=>c=="time")!=1||
                rollup.Fields.Any(f=>columns.Count(c=>c==f.TargetField)!=1))
                throw new InfluxClientException(InfluxFailure.Unsupported,"Rollup preview did not expose all requested fields.");
        }
        return chunks;
    }

    private Task<IReadOnlyList<QueryStreamChunk>> ReadMetadataChunksAsync(string? database,string query,CancellationToken token) =>
        SendAsync("query?"+(database is null?"":"db="+Uri.EscapeDataString(database)+"&")+"q="+Uri.EscapeDataString(query),
            async(response,_,ct)=>
            {
                const int limit=8*1024*1024;
                if(response.Content.Headers.ContentLength>limit) throw TooLarge();
                await using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var memory=new MemoryStream();
                var buffer=new byte[8192];
                while(true)
                {
                    int read=await stream.ReadAsync(buffer,ct).ConfigureAwait(false);
                    if(read==0) break;
                    if(memory.Length+read>limit) throw TooLarge();
                    memory.Write(buffer,0,read);
                }
                var chunks=InfluxQueryStream.Parse(memory.ToArray(),ct,allowUnnamedSeries:true).Take(1001).ToArray();
                if(chunks.Length>1000 || chunks.Any(c=>c.Partial)) throw TooLarge();
                return (IReadOnlyList<QueryStreamChunk>)Array.AsReadOnly(chunks);
            },token);

    public Task<QueryResultPage> ListTagValuesAsync(string database, string measurement, string tagKey, CancellationToken token = default) =>
        ListTagValuesPageAsync(database,measurement,tagKey,0,token);

    public Task<QueryResultPage> ListTagValuesPageAsync(string database,string measurement,string tagKey,int offset,CancellationToken token=default) =>
        MetadataAsync(database,"SHOW TAG VALUES FROM "+QuoteIdentifier(measurement)+" WITH KEY = "+
            QuoteIdentifier(tagKey)+MetadataPageSuffix(offset),token);

    private Task<QueryResultPage> MetadataAsync(string database,string query,CancellationToken token,int? localOffset=null)
    {
        ValidateDatabase(database);
        return SendAsync("query?db="+Uri.EscapeDataString(database)+"&q="+Uri.EscapeDataString(query),
            (response,_,ct)=>ParsePreviewAsync(response,200,ct,localOffset),token);
    }

    internal static string QuoteIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > 256 || identifier.Any(char.IsControl))
            throw new ArgumentException("Invalid identifier.");
        return "\"" + identifier.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>Only generates a fixed read-only query, never accepts raw executable InfluxQL.</summary>
    public Task<QueryResultPage> ReadMeasurementPreviewAsync(string database, string measurement, int limit = 200,
        CancellationToken token = default)
    {
        ValidateDatabase(database);
        if (limit < 1 || limit > QueryResultPage.MaxRows)
            throw new ArgumentOutOfRangeException(nameof(limit));
        if (_database is not null && measurement.Any(c=>c is '"' or '\\'))
            throw new ArgumentException("Ambiguous escaped measurement is disabled for scoped profiles.");
        string identifier = QuoteIdentifier(measurement);
        string query = "SELECT * FROM " + identifier + " ORDER BY time DESC LIMIT " +
            limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return SendAsync("query?db=" + Uri.EscapeDataString(database) + "&q=" + Uri.EscapeDataString(query),
            (response, _, ct) => ParsePreviewAsync(response, limit, ct), token);
    }

    /// <summary>
    /// Stream bounded JSON envelopes and result pages. Caller owns consumption and may stop/close
    /// the response at any time. The client does not promise server-side cancellation.
    /// </summary>
    public IAsyncEnumerable<QueryStreamChunk> ExecuteReadOnlyAsync(string database, string query,
        CancellationToken cancellationToken = default) => ExecuteReadOnlyAsync(database, query, _timeout, cancellationToken);

    public async IAsyncEnumerable<QueryStreamChunk> ExecuteReadOnlyAsync(string database, string query,
        TimeSpan requestTimeout, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (requestTimeout <= TimeSpan.Zero || requestTimeout > TimeSpan.FromMinutes(30))
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        ValidateDatabase(database);
        ReadOnlyInfluxQl.Validate(query, _database is not null);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Full-cache/export operations may request a longer bounded deadline.
        budget.CancelAfter(requestTimeout);
        // MiniInflux can report an empty successful query for an absent RP. Verify
        // the explicit policy in the same database before sending the canonical SELECT.
        if(RetentionQuery.TryParse(query,out string policy))
        {
            var policies=await QueryIoAsync(()=>ListRetentionPoliciesAsync(database,budget.Token),cancellationToken).ConfigureAwait(false);
            int column=Array.IndexOf(policies.Columns.ToArray(),"name");
            if(column<0||!Enumerable.Range(0,policies.RowCount).Any(row=>
                policies.GetValue(row,column).Kind==ResultValueKind.String&&policies.GetValue(row,column).Value==policy))
                throw new InfluxClientException(InfluxFailure.TargetMissing,"Selected retention policy was not found in the current database.");
        }
        var path = "query?db=" + Uri.EscapeDataString(database) + "&chunked=true&chunk_size=200&q=" + Uri.EscapeDataString(query);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, path));
        request.Headers.Authorization = _authorization;
        using var response = await QueryIoAsync(() => _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token),
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InfluxClientException(InfluxFailure.HttpStatus, $"InfluxDB HTTP status {(int)response.StatusCode}.", response.StatusCode);
        await using var body = await QueryIoAsync(() => response.Content.ReadAsStreamAsync(budget.Token), cancellationToken).ConfigureAwait(false);
        bool lastPartial = false;
        await using var envelopes = InfluxQueryStream.ReadObjectsAsync(body,
            (stream, buffer, ct) => QueryIoAsync(() => stream.ReadAsync(buffer, ct).AsTask(), cancellationToken), budget.Token)
            .GetAsyncEnumerator();
        while (await QueryIoAsync(() => envelopes.MoveNextAsync().AsTask(), cancellationToken).ConfigureAwait(false))
        {
            lastPartial = false;
            using var pages = InfluxQueryStream.Parse(envelopes.Current, budget.Token, allowUnnamedSeries:query.TrimStart().StartsWith("SHOW ",StringComparison.OrdinalIgnoreCase)).GetEnumerator();
            while (MoveQueryPage(pages, cancellationToken))
            {
                var chunk = pages.Current;
                lastPartial |= chunk.Partial;
                yield return chunk;
            }
        }
        if (lastPartial) throw InfluxQueryStream.Invalid();
    }

    private static bool MoveQueryPage(IEnumerator<QueryStreamChunk> pages, CancellationToken caller)
    {
        try { return pages.MoveNext(); }
        catch (OperationCanceledException) when (caller.IsCancellationRequested) { throw new OperationCanceledException(caller); }
        catch (OperationCanceledException) { throw new InfluxClientException(InfluxFailure.Timeout, "InfluxDB request timed out."); }
    }

    private static async Task<T> QueryIoAsync<T>(Func<Task<T>> operation, CancellationToken caller)
    {
        try { return await operation().ConfigureAwait(false); }
        catch (OperationCanceledException) when (caller.IsCancellationRequested) { throw new OperationCanceledException(caller); }
        catch (OperationCanceledException) { throw new InfluxClientException(InfluxFailure.Timeout, "InfluxDB request timed out."); }
        catch (HttpRequestException) { throw new InfluxClientException(InfluxFailure.Network, "InfluxDB network or TLS request failed."); }
        catch (IOException) { throw new InfluxClientException(InfluxFailure.Network, "InfluxDB response stream failed."); }
    }

    private void ValidateDatabase(string database)
    {
        if (string.IsNullOrWhiteSpace(database) || database.Length > 256 || database.Any(char.IsControl))
            throw new ArgumentException("Invalid database.");
        if (_database is not null && !string.Equals(_database, database, StringComparison.Ordinal))
            throw new InvalidOperationException("Database is outside this connection's configured scope.");
    }

    private static async Task<QueryResultPage> ParsePreviewAsync(HttpResponseMessage response, int limit, CancellationToken token,int? localOffset=null)
    {
        // Keep the response and the UI page bounded independently; no silent truncation.
        const int maxBytes = 8 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > maxBytes) throw TooLarge();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (read == 0) break;
            if (memory.Length + read > maxBytes) throw TooLarge();
            memory.Write(buffer, 0, read);
        }
        token.ThrowIfCancellationRequested();
        try
        {
            using var json = JsonDocument.Parse(memory.GetBuffer().AsMemory(0, (int)memory.Length));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckServerError(root);
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() != 1 || results[0].ValueKind != JsonValueKind.Object) throw Invalid();
            var result = results[0];
            CheckServerError(result);
            if (!result.TryGetProperty("series", out var series)) return new([], []);
            if (series.ValueKind != JsonValueKind.Array) throw Invalid();
            if (series.GetArrayLength() == 0) return new([], []);
            if (series.GetArrayLength() != 1 || series[0].ValueKind != JsonValueKind.Object) throw Invalid();
            var single = series[0];
            if (!single.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array ||
                columns.GetArrayLength() > QueryResultPage.MaxColumns) throw Invalid();
            var headers = new List<string>(columns.GetArrayLength());
            foreach (var col in columns.EnumerateArray())
            {
                if (col.ValueKind != JsonValueKind.String) throw Invalid();
                headers.Add(col.GetString()!);
            }
            if (!single.TryGetProperty("values", out var values)) return new(headers, []);
            if (values.ValueKind != JsonValueKind.Array || localOffset is null && values.GetArrayLength() > limit) throw Invalid();
            IEnumerable<IReadOnlyList<ResultValue>> ReadRows()
            {
                foreach (var row in values.EnumerateArray().Skip(localOffset??0).Take(limit))
                {
                    token.ThrowIfCancellationRequested();
                    if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() > headers.Count) throw Invalid();
                    yield return row.EnumerateArray().Select(ResultValue.FromJson).ToArray();
                }
            }
            return new(headers, ReadRows());
        }
        catch (JsonException) { throw Invalid(); }
        catch (InvalidDataException) { throw TooLarge(); }
    }

    private async Task<T> SendAsync<T>(string path,
        Func<HttpResponseMessage, long, CancellationToken, Task<T>> parse, CancellationToken callerToken,
        HttpContent? content = null, TimeSpan? requestTimeout = null, HttpMethod? method = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        budget.CancelAfter(requestTimeout ?? _timeout);
        using var request = new HttpRequestMessage(method ?? (content is null ? HttpMethod.Get : HttpMethod.Post), new Uri(_baseUri, path));
        request.Content = content;
        request.Headers.Authorization = _authorization;
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InfluxClientException(InfluxFailure.HttpStatus,
                    $"InfluxDB HTTP status {(int)response.StatusCode}.", response.StatusCode);
            return await parse(response, started, budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(callerToken);
        }
        catch (OperationCanceledException)
        {
            throw new InfluxClientException(InfluxFailure.Timeout, "InfluxDB request timed out.");
        }
        catch (HttpRequestException)
        {
            throw new InfluxClientException(InfluxFailure.Network, "InfluxDB network or TLS request failed.");
        }
        catch (IOException)
        {
            throw new InfluxClientException(InfluxFailure.Network, "InfluxDB response stream failed.");
        }
    }

    /// <summary>Execute one factory-created management command by POST, without retries.
    /// A transport failure or timeout does not establish whether the server applied the command.</summary>
    public async Task<ManagementResult> ExecuteManagementAsync(ManagementCommand command, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateDatabase(command.Database);
        if (command.RequiresUnrestricted && _database is not null)
            throw new InvalidOperationException("This management command requires an unrestricted profile.");
        token.ThrowIfCancellationRequested();
        if (_miniInflux && command.RequiresExtendedRetentionOptions)
            throw new InfluxClientException(InfluxFailure.Unsupported, "MiniInflux does not support these retention options.");
        if (command.ServerScoped)
        {
            // The dialog catalog can be stale; servers may accept a duplicate
            // CREATE / nonexistent DROP as a successful no-op.
            bool exists=(await ListDatabasesAsync(token).ConfigureAwait(false)).Contains(command.Database,StringComparer.Ordinal);
            if(exists&&!command.Destructive)
                throw new InfluxClientException(InfluxFailure.TargetExists,"Database already exists.");
            if(!exists&&command.Destructive)
                throw new InfluxClientException(InfluxFailure.TargetMissing,"Database no longer exists.");
        }
        if (command.RequiresExtendedRetentionOptions || command.CreatesRetentionPolicy)
        {
            // MiniInflux v0.11 silently ignores replica/shard options and can implicitly create a
            // missing database during CREATE RP. Inspect without writing before allowing either path.
            var policies = await ListRetentionPoliciesAsync(command.Database, token).ConfigureAwait(false);
            if (command.RequiresExtendedRetentionOptions &&
                !policies.Columns.Contains("shardGroupDuration", StringComparer.Ordinal))
                throw new InfluxClientException(InfluxFailure.Unsupported, "Server does not expose advanced retention options.");
            if (command.CreatesRetentionPolicy)
            {
                if (policies.RowCount == 0 && (_database is not null ||
                    !(await ListDatabasesAsync(token).ConfigureAwait(false)).Contains(command.Database, StringComparer.Ordinal)))
                    throw new InfluxClientException(InfluxFailure.TargetMissing, "Cannot verify the target database exists.");
                int nameIndex = Array.IndexOf(policies.Columns.ToArray(), "name");
                if (nameIndex >= 0 && Enumerable.Range(0, policies.RowCount).Any(row =>
                        policies.GetValue(row, nameIndex).Value == command.Target))
                    throw new InfluxClientException(InfluxFailure.TargetExists, "The retention policy already exists.");
            }
        }
        if(command.Selection is { } selection)
        {
            // Only typed, observed tag keys are allowed. Recheck against server at the last possible moment.
            var keys=await ListTagKeysAsync(selection.Database,selection.Measurement,token).ConfigureAwait(false);
            int key=Array.IndexOf(keys.Columns.ToArray(),"tagKey");
            if(key<0 || selection.Tags.Any(t=>!Enumerable.Range(0,keys.RowCount).Any(r=>keys.GetValue(r,key).Value==t.Key)))
                throw new InfluxClientException(InfluxFailure.TargetMissing,"A selected tag key does not exist.");
            if(command.SelectedSeriesKey is { } expected)
            {
                // A selected key may share all its tags with a different series
                // that has extra tags. Read at most two matches across all returned
                // chunks, not merely the first row, and fail closed on ambiguity.
                var matches=await ReadMetadataChunksAsync(selection.Database,
                    "SHOW SERIES"+selection.FromWhere+" LIMIT 2",token).ConfigureAwait(false);
                int count=0; bool same=false;
                foreach(var chunk in matches)
                {
                    var page=chunk.Page;
                    if(chunk.StatementId!=0||chunk.Partial||chunk.Tags.Count!=0)throw Invalid();
                    if(page.RowCount==0)continue;
                    if(page.Columns.Count!=1||page.Columns[0]!="key")throw Invalid();
                    for(int row=0;row<page.RowCount;row++)
                    {
                        var value=page.GetValue(row,0);
                        if(value.Kind!=ResultValueKind.String||string.IsNullOrEmpty(value.Value))throw Invalid();
                        if(++count>1)throw new InfluxClientException(InfluxFailure.AmbiguousTarget,"More than one Series matches the selected key's tags.");
                        same=StringComparer.Ordinal.Equals(value.Value,expected);
                    }
                }
                if(count!=1||!same)throw new InfluxClientException(InfluxFailure.TargetMissing,"Selected Series no longer matches.");
            }
            else if((await ListSeriesPageAsync(selection,0,token).ConfigureAwait(false)).RowCount==0)
                throw new InfluxClientException(InfluxFailure.TargetMissing,"No Series match the selected predicates.");
        }
        if(command.Rollup is { } rollup)
        {
            var policies=await ListRetentionPoliciesAsync(command.Database,token).ConfigureAwait(false);
            int name=Array.IndexOf(policies.Columns.ToArray(),"name");
            bool Exists(string rp)=>name>=0 && Enumerable.Range(0,policies.RowCount).Any(r=>policies.GetValue(r,name).Value==rp);
            if(!Exists(rollup.SourcePolicy)||!Exists(rollup.TargetPolicy))
                throw new InfluxClientException(InfluxFailure.TargetMissing,"Source or target retention policy is absent.");
        }
        if(command.CqOperation!=0)
        {
            if(!(await ListDatabasesAsync(token).ConfigureAwait(false)).Contains(command.Database,StringComparer.Ordinal))
                throw new InfluxClientException(InfluxFailure.TargetMissing,"Database does not exist.");
            bool exists=(await ListContinuousQueriesAsync(command.Database,token).ConfigureAwait(false)).Any(c=>c.Name==command.Target);
            if(command.CqOperation==1 && exists) throw new InfluxClientException(InfluxFailure.TargetExists,"Continuous query already exists.");
            if(command.CqOperation==2 && !exists) throw new InfluxClientException(InfluxFailure.TargetMissing,"Continuous query no longer exists.");
        }
        var fields = new List<KeyValuePair<string, string>> { new("q", command.Sql) };
        if (!command.ServerScoped) fields.Add(new("db", command.Database));
        using var form = new FormUrlEncodedContent(fields);
        return await SendAsync("query", ParseMutationAsync, token, form, command.IsBackfill ? TimeSpan.FromMinutes(10) : null).ConfigureAwait(false);
    }

    private static async Task<ManagementResult> ParseMutationAsync(HttpResponseMessage response, long _, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > MetadataLimit) throw TooLarge();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;
            if (memory.Length + read > MetadataLimit) throw TooLarge();
            memory.Write(buffer, 0, read);
        }
        try
        {
            using var doc = JsonDocument.Parse(memory.GetBuffer().AsMemory(0, (int)memory.Length));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckServerError(root);
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() != 1 || results[0].ValueKind != JsonValueKind.Object) throw Invalid();
            var result = results[0];
            CheckServerError(result);
            if(result.TryGetProperty("partial",out var partial) && partial.ValueKind!=JsonValueKind.False) throw Invalid();
            if (result.TryGetProperty("statement_id", out var id) &&
                (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int number) || number != 0)) throw Invalid();
            long? written=null;
            if(result.TryGetProperty("series",out var series) && series.ValueKind==JsonValueKind.Array)
            {
                foreach(var item in series.EnumerateArray())
                {
                    if(!item.TryGetProperty("columns",out var cols)||cols.ValueKind!=JsonValueKind.Array ||
                       !item.TryGetProperty("values",out var rows)||rows.ValueKind!=JsonValueKind.Array) continue;
                    int index=Array.FindIndex(cols.EnumerateArray().ToArray(),c=>c.ValueKind==JsonValueKind.String&&c.GetString()=="written");
                    if(index<0) continue;
                    foreach(var row in rows.EnumerateArray())
                    {
                        if(row.ValueKind!=JsonValueKind.Array||row.GetArrayLength()<=index||
                           row[index].ValueKind!=JsonValueKind.Number||!row[index].TryGetInt64(out long count)||count<0) throw Invalid();
                        try { written=checked((written??0)+count); } catch(OverflowException) { throw Invalid(); }
                    }
                }
            }
            return new(written);
        }
        catch (JsonException) { throw Invalid(); }
    }

    private static async Task<IReadOnlyList<string>> ParseDatabasesAsync(
        HttpResponseMessage response, long _, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > MetadataLimit)
            throw TooLarge();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (read == 0) break;
            if (memory.Length + read > MetadataLimit) throw TooLarge();
            memory.Write(buffer, 0, read);
        }

        token.ThrowIfCancellationRequested();
        try
        {
            using var json = JsonDocument.Parse(memory.GetBuffer().AsMemory(0, (int)memory.Length));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckServerError(root);
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() != 1) throw Invalid();
            var result = results[0];
            if (result.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckServerError(result);
            if (!result.TryGetProperty("series", out var series)) return Array.Empty<string>();
            if (series.ValueKind != JsonValueKind.Array) throw Invalid();

            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in series.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array ||
                    !item.TryGetProperty("values", out var rows) || rows.ValueKind != JsonValueKind.Array) throw Invalid();
                var nameIndex = -1;
                for (var i = 0; i < columns.GetArrayLength(); i++)
                {
                    if (columns[i].ValueKind != JsonValueKind.String) throw Invalid();
                    if (columns[i].GetString() == "name")
                    {
                        if (nameIndex != -1) throw Invalid();
                        nameIndex = i;
                    }
                }
                if (nameIndex < 0) throw Invalid();
                foreach (var row in rows.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != columns.GetArrayLength() ||
                        row[nameIndex].ValueKind != JsonValueKind.String) throw Invalid();
                    var name = row[nameIndex].GetString();
                    if (string.IsNullOrEmpty(name)) throw Invalid();
                    if (seen.Add(name)) names.Add(name);
                }
            }
            return names.AsReadOnly();
        }
        catch (JsonException) { throw Invalid(); }
    }

    private static void CheckServerError(JsonElement obj)
    {
        if (obj.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw new InfluxClientException(InfluxFailure.ServerError,
                "InfluxDB reported an error in the response. Server text omitted to avoid exposing credentials.");
    }

    private static InfluxClientException Invalid() =>
        new(InfluxFailure.InvalidResponse, "InfluxDB metadata response is invalid.");
    private static InfluxClientException TooLarge() =>
        new(InfluxFailure.ResponseTooLarge, "InfluxDB response exceeds the configured size limit.");

    public void Dispose() => _http.Dispose();
}
