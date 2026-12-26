using System.Text.Encodings.Web;
using System.Text.Json;

namespace InfluxdbManager.Core;

/// <summary>Versioned by its caller. Positional columns and missing indexes retain duplicate aliases and null/missing distinctions.</summary>
internal static class QueryChunkCodec
{
    internal static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static void Write(Utf8JsonWriter w, QueryStreamChunk chunk, CancellationToken token)
    {
        w.WriteStartObject();
        w.WriteNumber("statement_id", chunk.StatementId);
        if (chunk.SeriesName is null) w.WriteNull("series"); else w.WriteString("series", chunk.SeriesName);
        w.WritePropertyName("tags");
        w.WriteStartObject();
        foreach (var tag in chunk.Tags) w.WriteString(tag.Key, tag.Value);
        w.WriteEndObject();
        w.WriteBoolean("partial", chunk.Partial);
        w.WriteStartArray("columns");
        foreach (string name in chunk.Page.Columns) w.WriteStringValue(name);
        w.WriteEndArray();
        w.WriteStartArray("rows");
        for (int row = 0; row < chunk.Page.RowCount; row++)
        {
            token.ThrowIfCancellationRequested();
            w.WriteStartArray();
            for (int col = 0; col < chunk.Page.Columns.Count; col++) WriteValue(w, chunk.Page.GetValue(row, col));
            w.WriteEndArray();
        }
        w.WriteEndArray();
        // Positional missing indexes rather than ambiguous JSON nulls.
        w.WriteStartArray("missing");
        for (int row = 0; row < chunk.Page.RowCount; row++)
        {
            token.ThrowIfCancellationRequested();
            w.WriteStartArray();
            for (int col = 0; col < chunk.Page.Columns.Count; col++)
                if (chunk.Page.GetValue(row, col).Kind == ResultValueKind.Missing) w.WriteNumberValue(col);
            w.WriteEndArray();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    internal static void WriteValue(Utf8JsonWriter w, ResultValue v)
    {
        switch (v.Kind)
        {
            case ResultValueKind.Missing:
            case ResultValueKind.Null: w.WriteNullValue(); break;
            case ResultValueKind.String: w.WriteStringValue(v.Value ?? ""); break;
            case ResultValueKind.Number:
            case ResultValueKind.Boolean:
            case ResultValueKind.Json:
                if (v.Value is null) throw new InvalidDataException("Missing raw value.");
                w.WriteRawValue(v.Value, skipInputValidation: false);
                break;
            default: throw new InvalidDataException("Unknown value kind.");
        }
    }

    internal static QueryStreamChunk Read(byte[] bytes, CancellationToken token)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            int id = root.GetProperty("statement_id").GetInt32();
            string? series = root.GetProperty("series").GetString();
            var tags = root.GetProperty("tags").EnumerateObject()
                .Select(x => new KeyValuePair<string, string>(x.Name, x.Value.GetString() ?? throw new InvalidDataException()))
                .Take(257).ToArray();
            if (tags.Length > 256) throw new InvalidDataException("Too many tags.");
            bool partial = root.GetProperty("partial").GetBoolean();
            var headers = root.GetProperty("columns").EnumerateArray()
                .Select(x => x.GetString() ?? throw new InvalidDataException()).Take(QueryResultPage.MaxColumns + 1).ToArray();
            if (headers.Length > QueryResultPage.MaxColumns) throw new InvalidDataException("Too many columns.");
            var rows = root.GetProperty("rows");
            var missing = root.GetProperty("missing");
            if (rows.GetArrayLength() != missing.GetArrayLength() || rows.GetArrayLength() > QueryResultPage.MaxRows)
                throw new InvalidDataException("Invalid page indexes.");
            IEnumerable<IReadOnlyList<ResultValue>> ReadRows()
            {
                for (int row = 0; row < rows.GetArrayLength(); row++)
                {
                    token.ThrowIfCancellationRequested();
                    if (rows[row].GetArrayLength() != headers.Length) throw new InvalidDataException("Invalid row width.");
                    var data = rows[row].EnumerateArray().Select(ResultValue.FromJson).ToArray();
                    foreach (var index in missing[row].EnumerateArray())
                    {
                        int col = index.GetInt32();
                        if ((uint)col >= (uint)data.Length || data[col].Kind != ResultValueKind.Null)
                            throw new InvalidDataException("Invalid missing field index.");
                        data[col] = default;
                    }
                    yield return data;
                }
            }
            return new(id, series, Array.AsReadOnly(tags), partial, new(headers, ReadRows()));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new InvalidDataException("Invalid cached result page."); }
    }
}
