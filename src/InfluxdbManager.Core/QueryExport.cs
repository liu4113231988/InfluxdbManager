using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace InfluxdbManager.Core;

public enum QueryExportFormat { Csv, CsvWide, Json }
public sealed record QueryExportStats(long Pages, long Rows);

/// <summary>Stream a complete result to a sibling temporary file; only commit once enumeration and flush succeed.</summary>
public static class QueryExport
{
    public static async Task<QueryExportStats> WriteAsync(IAsyncEnumerable<QueryStreamChunk> source,
        string destination, QueryExportFormat format, bool overwrite = false,
        Action<QueryExportStats>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (format is not (QueryExportFormat.Csv or QueryExportFormat.CsvWide or QueryExportFormat.Json)) throw new ArgumentOutOfRangeException(nameof(format));
        if (!Path.IsPathFullyQualified(destination)) throw new ArgumentException("Export destination must be an absolute file path.");
        destination = Path.GetFullPath(destination);
        var expected = Stamp(destination);
        if (expected is not null && !overwrite) throw new IOException("Destination exists.");
        string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("No destination directory.");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException();
        string temporary = Path.Combine(parent, ".influx-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        long pages = 0, rows = 0;
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                if (format == QueryExportFormat.Json)
                {
                    using var writer = new Utf8JsonWriter(file, QueryChunkCodec.WriterOptions);
                    writer.WriteStartObject();
                    writer.WriteString("format", "InfluxdbManager.query.v1");
                    writer.WriteStartArray("chunks");
                    await foreach (var chunk in source.WithCancellation(token).ConfigureAwait(false))
                    {
                        QueryChunkCodec.Write(writer, chunk, token);
                        await writer.FlushAsync(token).ConfigureAwait(false);
                        pages++; rows += chunk.Page.RowCount; progress?.Invoke(new(pages, rows));
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    await writer.FlushAsync(token).ConfigureAwait(false);
                }
                else if (format == QueryExportFormat.CsvWide)
                {
                    await using var writer = new StreamWriter(file, new UTF8Encoding(true, true), 65536, leaveOpen: true)
                        { NewLine = "\r\n" };
                    string[]? columns = null;
                    await foreach (var chunk in source.WithCancellation(token).ConfigureAwait(false))
                    {
                        pages++;
                        if (chunk.Page.Columns.Count == 0 && chunk.Page.RowCount == 0)
                            continue;
                        if (columns is null)
                        {
                            columns = chunk.Page.Columns.ToArray();
                            await CsvRecord(writer, ["__series", "__tags_json", "__batch", "__row", "__statement_id",
                                ..columns.Select(SafeSpreadsheetText)], token).ConfigureAwait(false);
                        }
                        else if (!columns.SequenceEqual(chunk.Page.Columns, StringComparer.Ordinal))
                            throw new InvalidDataException("Column schemas differ; use long CSV or JSON.");
                        string tags = JsonObjectText(w =>
                        {
                            w.WriteStartObject();
                            foreach (var tag in chunk.Tags) w.WriteString(tag.Key, tag.Value);
                            w.WriteEndObject();
                        });
                        string batch = pages.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        for (int row = 0; row < chunk.Page.RowCount; row++)
                        {
                            token.ThrowIfCancellationRequested();
                            var fields = new string[5 + columns.Length];
                            fields[0] = SafeSpreadsheetText(chunk.SeriesName ?? "");
                            fields[1] = tags;
                            fields[2] = batch;
                            fields[3] = (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            fields[4] = chunk.StatementId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                            for (int c = 0; c < columns.Length; c++)
                            {
                                var v = chunk.Page.GetValue(row, c);
                                fields[c + 5] = v.Kind switch
                                {
                                    ResultValueKind.Null => "NULL",
                                    ResultValueKind.Missing => "",
                                    ResultValueKind.Number or ResultValueKind.Boolean => v.Value ?? "",
                                    _ => SafeSpreadsheetText(v.Value ?? "")
                                };
                            }
                            await CsvRecord(writer, fields, token).ConfigureAwait(false);
                        }
                        await writer.FlushAsync(token).ConfigureAwait(false);
                        rows += chunk.Page.RowCount; progress?.Invoke(new(pages, rows));
                    }
                    if (columns is null) await CsvRecord(writer, ["__series", "__tags_json", "__batch", "__row", "__statement_id"], token).ConfigureAwait(false);
                    await writer.FlushAsync(token).ConfigureAwait(false);
                }
                else
                {
                    // A rectangular long-form CSV handles changing schemas and duplicate aliases
                    // without flattening unrelated Series. JSON-encoded text fields protect
                    // spreadsheet readers against formulas and preserve the original strings.
                    await using var writer = new StreamWriter(file, new UTF8Encoding(true, true), 65536, leaveOpen: true)
                        { NewLine = "\r\n" };
                    await writer.WriteLineAsync("record,batch,statement_id,series_json,tags_json,partial,row,column,column_name_json,kind,value_json,columns_json").ConfigureAwait(false);
                    await foreach (var chunk in source.WithCancellation(token).ConfigureAwait(false))
                    {
                        pages++;
                        var schema = JsonObjectText(w =>
                        {
                            w.WriteStartArray();
                            foreach (var c in chunk.Page.Columns) w.WriteStringValue(c);
                            w.WriteEndArray();
                        });
                        var tags = JsonObjectText(w =>
                        {
                            w.WriteStartObject();
                            foreach (var tag in chunk.Tags) w.WriteString(tag.Key, tag.Value);
                            w.WriteEndObject();
                        });
                        var batch = pages.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var statement = chunk.StatementId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        await CsvRecord(writer, ["schema", batch, statement, JsonString(chunk.SeriesName), tags,
                            chunk.Partial ? "true" : "false", "", "", "", "", "", schema], token).ConfigureAwait(false);
                        var columnNames = chunk.Page.Columns.Select(JsonString).ToArray();
                        for (int row = 0; row < chunk.Page.RowCount; row++)
                        {
                            token.ThrowIfCancellationRequested();
                            var rowIndex = (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            if (chunk.Page.Columns.Count == 0)
                                await CsvRecord(writer, ["row", batch, statement, "", "", "", rowIndex, "", "", "", "", ""], token).ConfigureAwait(false);
                            for (int col = 0; col < chunk.Page.Columns.Count; col++)
                            {
                                var value = chunk.Page.GetValue(row, col);
                                string raw = value.Kind == ResultValueKind.Missing ? "" :
                                    value.Kind == ResultValueKind.String ? JsonString(value.Value ?? "") :
                                    value.Kind == ResultValueKind.Null ? "null" : value.Value ?? "";
                                await CsvRecord(writer, ["cell", batch, statement, "", "", "", rowIndex,
                                    (col + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), columnNames[col],
                                    value.Kind.ToString(), raw, ""], token).ConfigureAwait(false);
                            }
                        }
                        await writer.FlushAsync(token).ConfigureAwait(false);
                        rows += chunk.Page.RowCount; progress?.Invoke(new(pages, rows));
                    }
                    await writer.FlushAsync(token).ConfigureAwait(false);
                }
                await file.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (Stamp(destination) != expected) throw new IOException("Destination changed during export.");
            // The selected file is never opened/truncated while streaming.
            if (expected is null) File.Move(temporary, destination, overwrite: false);
            else File.Replace(temporary, destination, null);
            return new(pages, rows);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static FileStamp? Stamp(string path)
    {
        if (Directory.Exists(path)) throw new IOException("Destination is a directory.");
        if (!File.Exists(path)) return null;
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse-point destinations are unsupported.");
        return new(info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc);
    }
    private sealed record FileStamp(long Length, DateTime Created, DateTime Modified);

    private static string JsonString(string? value) => value is null ? "null" :
        "\"" + JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";

    private static string JsonObjectText(Action<Utf8JsonWriter> action)
    {
        using var memory = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memory, QueryChunkCodec.WriterOptions)) { action(writer); writer.Flush(); }
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    private static string SafeSpreadsheetText(string text)
    {
        if(text.Length==0)return text;
        // Spreadsheet programs may ignore leading whitespace, BOM or invisible
        // formatting characters before recognizing formula operators.
        if(text[0] is '\t' or '\r' or '\n')return "'"+text;
        int start=0;
        while(start<text.Length&&(char.IsWhiteSpace(text[start])||
            char.GetUnicodeCategory(text[start])==System.Globalization.UnicodeCategory.Format))start++;
        return start<text.Length&&text[start] is '=' or '+' or '-' or '@'?"'"+text:text;
    }

    private static Task CsvRecord(StreamWriter writer, string[] fields, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string line = string.Join(",", fields.Select(x => "\"" + x.Replace("\"", "\"\"") + "\""));
        return writer.WriteLineAsync(line.AsMemory(), token);
    }
}
