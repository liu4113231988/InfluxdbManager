using System.Runtime.CompilerServices;
using System.Text.Json;

namespace InfluxdbManager.Core;

public sealed record QueryStreamChunk(int StatementId, string? SeriesName, IReadOnlyList<KeyValuePair<string, string>> Tags,
    bool Partial, QueryResultPage Page)
{
    public long TextLength => Page.TextLength + (SeriesName?.Length ?? 0) + Tags.Sum(x => (long)x.Key.Length + x.Value.Length);
}

internal static class InfluxQueryStream
{
    internal const int MaxEnvelopeBytes = 8 * 1024 * 1024;

    // InfluxDB chunked JSON consists of successive top-level objects, usually newline-delimited.
    // Frame whole objects with bounded memory even if arbitrary network reads split tokens.
    internal static async IAsyncEnumerable<byte[]> ReadObjectsAsync(Stream stream,
        Func<Stream, Memory<byte>, CancellationToken, Task<int>> read,
        [EnumeratorCancellation] CancellationToken token)
    {
        byte[] buffer = new byte[8192];
        using var envelope = new MemoryStream();
        int depth = 0;
        bool inString = false, escaped = false;
        bool any = false;
        int n;
        while ((n = await read(stream, buffer, token).ConfigureAwait(false)) != 0)
        {
            int segment = depth > 0 ? 0 : -1;
            for (int i = 0; i < n; i++)
            {
                byte b = buffer[i];
                if (depth == 0)
                {
                    if (b is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') continue;
                    if (b != (byte)'{') throw Invalid();
                    segment = i;
                    depth = 1;
                    continue;
                }
                if (inString)
                {
                    if (escaped) escaped = false;
                    else if (b == (byte)'\\') escaped = true;
                    else if (b == (byte)'"') inString = false;
                }
                else if (b == (byte)'"') inString = true;
                else if (b is (byte)'{' or (byte)'[')
                {
                    if (++depth > 64) throw Invalid();
                }
                else if (b is (byte)'}' or (byte)']')
                {
                    if (--depth == 0)
                    {
                        if (b != (byte)'}') throw Invalid();
                        Append(envelope, buffer, segment, i - segment + 1);
                        token.ThrowIfCancellationRequested();
                        any = true;
                        yield return envelope.ToArray();
                        envelope.SetLength(0);
                        segment = -1;
                    }
                }
            }
            if (segment >= 0) Append(envelope, buffer, segment, n - segment);
        }
        token.ThrowIfCancellationRequested();
        if (!any || depth != 0 || inString || escaped) throw Invalid();
    }

    private static void Append(MemoryStream buffer, byte[] source, int start, int count)
    {
        if (start < 0 || count < 0) throw Invalid();
        if (buffer.Length + count > MaxEnvelopeBytes) throw TooLarge();
        buffer.Write(source, start, count);
    }

    internal static IEnumerable<QueryStreamChunk> Parse(byte[] data, CancellationToken token, bool allowUnnamedSeries = false)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(data); }
        catch (JsonException) { throw Invalid(); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckError(root);
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() != 1) throw Invalid();
            var result = results[0];
            if (result.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckError(result);
            var statementId = 0;
            if (result.TryGetProperty("statement_id", out var id) && (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out statementId) || statementId != 0))
                throw Invalid();
            bool resultPartial = Partial(result);
            if (!result.TryGetProperty("series", out var series) || series.ValueKind == JsonValueKind.Array && series.GetArrayLength() == 0)
            {
                yield return new(statementId, null, [], resultPartial, new([], []));
                yield break;
            }
            if (series.ValueKind != JsonValueKind.Array) throw Invalid();
            foreach (var item in series.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (item.ValueKind != JsonValueKind.Object) throw Invalid();
                string? name = null;
                if(item.TryGetProperty("name",out var sn))
                {
                    if(sn.ValueKind!=JsonValueKind.String||sn.GetString() is not{} textName||textName.Length>4096)throw Invalid();
                    name=textName;
                }
                else if(!allowUnnamedSeries)throw Invalid();
                var tags = new List<KeyValuePair<string, string>>();
                long tagChars = 0;
                if (item.TryGetProperty("tags", out var tagObject))
                {
                    if (tagObject.ValueKind != JsonValueKind.Object) throw Invalid();
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var tag in tagObject.EnumerateObject())
                    {
                        if (tag.Value.ValueKind != JsonValueKind.String || tag.Value.GetString() is not { } value ||
                            !keys.Add(tag.Name) || tags.Count >= 256) throw Invalid();
                        tagChars += tag.Name.Length + value.Length;
                        if (tagChars > 1024 * 1024) throw TooLarge();
                        tags.Add(new(tag.Name, value));
                    }
                }
                bool partial = resultPartial || Partial(item);
                if(allowUnnamedSeries && !item.TryGetProperty("columns",out _) && !item.TryGetProperty("values",out _))
                {
                    // SHOW DIAGNOSTICS may return a named but empty section (e.g. cq).
                    yield return new(statementId,name,tags.AsReadOnly(),partial,new([],[]));
                    continue;
                }
                if (!item.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array ||
                    columns.GetArrayLength() > QueryResultPage.MaxColumns) throw Invalid();
                var headers = new List<string>(columns.GetArrayLength());
                foreach (var col in columns.EnumerateArray())
                {
                    if (col.ValueKind != JsonValueKind.String || col.GetString() is not { } text || text.Length > 4096) throw Invalid();
                    headers.Add(text);
                }
                var readOnlyTags = tags.AsReadOnly();
                if (!item.TryGetProperty("values", out var rows))
                {
                    yield return new(statementId, name, readOnlyTags, partial, new(headers, []));
                    continue;
                }
                if (rows.ValueKind != JsonValueKind.Array) throw Invalid();
                if (rows.GetArrayLength() == 0)
                {
                    yield return new(statementId, name, readOnlyTags, partial, new(headers, []));
                    continue;
                }
                var pageRows = new List<IReadOnlyList<ResultValue>>(200);
                int index = 0, rowCount = rows.GetArrayLength();
                foreach (var row in rows.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() > headers.Count) throw Invalid();
                    pageRows.Add(row.EnumerateArray().Select(ResultValue.FromJson).ToArray());
                    index++;
                    if (pageRows.Count == 200 || index == rowCount)
                    {
                        QueryResultPage page;
                        try { page = new(headers, pageRows); }
                        catch (InvalidDataException) { throw TooLarge(); }
                        yield return new(statementId, name, readOnlyTags, partial, page);
                        pageRows.Clear();
                    }
                }
            }
        }
    }

    private static bool Partial(JsonElement obj)
    {
        if (!obj.TryGetProperty("partial", out var partial)) return false;
        if (partial.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
        return partial.GetBoolean();
    }

    private static void CheckError(JsonElement obj)
    {
        if (obj.TryGetProperty("error", out var e) && e.ValueKind != JsonValueKind.Null)
            throw new InfluxClientException(InfluxFailure.ServerError, "Server reported a query error (raw text omitted).");
    }

    internal static InfluxClientException Invalid() =>
        new(InfluxFailure.InvalidResponse, "Incomplete or invalid InfluxDB streaming response.");

    internal static InfluxClientException TooLarge() =>
        new(InfluxFailure.ResponseTooLarge, "InfluxDB streaming envelope or page exceeds the configured size limit.");
}
