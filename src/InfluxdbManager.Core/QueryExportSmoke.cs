using System.Runtime.CompilerServices;
using System.Text.Json;

namespace InfluxdbManager.Core;

internal static class QueryExportSmoke
{
    internal static async Task VerifyAsync()
    {
        string path = Path.Combine(Path.GetTempPath(), "influx-export-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            var chunk = new QueryStreamChunk(0, "m,中文", [new("site", "a\"b")], true,
                new QueryResultPage(["同名", "同名", "empty", "missing", "nullable"],
                [[new(ResultValueKind.Number, "9223372036854775807"), new(ResultValueKind.String, "=1+2,\r\n中文\""),
                    new(ResultValueKind.String, ""), default, new(ResultValueKind.Null, null)]]));
            var other = new QueryStreamChunk(0, "n", [], false, new QueryResultPage(["other"], [[new(ResultValueKind.Boolean, "true")]]));
            using (var spool = new QueryResultSpool(path))
            {
                await spool.AppendAsync(chunk);
                await spool.AppendAsync(other);
                await spool.CompleteAsync();
                Require(spool.PageCount == 2 && spool.RowCount == 2, "spool counts");
                var copy = await spool.ReadPageAsync(0);
                Require(copy.Page.Columns.SequenceEqual(chunk.Page.Columns) && copy.Tags.SequenceEqual(chunk.Tags) &&
                    copy.Page.GetValue(0,0).Value == "9223372036854775807" &&
                    copy.Page.GetValue(0,1).Value == chunk.Page.GetValue(0,1).Value &&
                    copy.Page.GetValue(0,2).Kind == ResultValueKind.String && copy.Page.GetValue(0,2).Value == "" &&
                    copy.Page.GetValue(0,3).Kind == ResultValueKind.Missing && copy.Page.GetValue(0,4).Kind == ResultValueKind.Null,
                    "spool typed round-trip");
                string jp = Path.Combine(path, "out.json");
                var stats = await QueryExport.WriteAsync(spool.ReadAllAsync(), jp, QueryExportFormat.Json);
                Require(stats == new QueryExportStats(2, 2), "JSON export stats");
                using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(jp));
                var first = doc.RootElement.GetProperty("chunks")[0];
                Require(first.GetProperty("rows")[0][0].GetRawText() == "9223372036854775807" &&
                    first.GetProperty("rows")[0][1].GetString() == chunk.Page.GetValue(0,1).Value &&
                    first.GetProperty("missing")[0][0].GetInt32() == 3, "JSON export raw values");
                var cp = Path.Combine(path,"out.csv");
                await QueryExport.WriteAsync(spool.ReadAllAsync(), cp, QueryExportFormat.Csv);
                var csv = await File.ReadAllTextAsync(cp);
                Require(csv.Contains("9223372036854775807") && csv.Contains("中文") && csv.Contains("\"\"=1+2") &&
                    csv.Contains("\"Missing\",\"\""), "long CSV types or escaping");
                string wp = Path.Combine(path, "wide.csv");
                await QueryExport.WriteAsync(Only(chunk), wp, QueryExportFormat.CsvWide);
                string wide = await File.ReadAllTextAsync(wp);
                Require(wide.Contains("\"__statement_id\"")&&wide.Contains("9223372036854775807") && wide.Contains("'=1+2,\r\n中文\"\"") &&
                    wide.Contains("\"同名\",\"同名\""), "wide CSV escaping or formula protection");
                try { await QueryExport.WriteAsync(spool.ReadAllAsync(), wp, QueryExportFormat.CsvWide, true); throw new Exception("Mixed schema silently accepted."); }
                catch (InvalidDataException) { }
                Require(await File.ReadAllTextAsync(wp) == wide, "Schema mismatch replaced old file.");
                string statements=Path.Combine(path,"statements.csv");
                var textChunk=new QueryStreamChunk(0,"m",[],false,new QueryResultPage(["value"],[[new(ResultValueKind.String,"\uFEFF=1+2")]]));
                await QueryExport.WriteAsync(Two(textChunk,textChunk with{StatementId=1}),statements,QueryExportFormat.CsvWide);
                string multi=await File.ReadAllTextAsync(statements);
                Require(multi.Contains("\"__statement_id\"")&&multi.Contains("\"1\",\"'\uFEFF=1+2\"")&&multi.Contains("\"0\",\"'\uFEFF=1+2\""),"Wide CSV lost statement identity or escaped invisible-prefixed formula.");
                using var cancel = new CancellationTokenSource();
                try
                {
                    await QueryExport.WriteAsync(Only(chunk), wp, QueryExportFormat.Json, true,
                        _ => cancel.Cancel(), cancel.Token);
                    throw new Exception("Cancellation ignored.");
                }
                catch (OperationCanceledException) { }
                Require(await File.ReadAllTextAsync(wp) == wide, "Cancellation replaced old file.");
                try { await QueryExport.WriteAsync(Failing(chunk), wp, QueryExportFormat.Json, true); throw new Exception("Incomplete export accepted."); }
                catch (InvalidDataException) { }
                Require(await File.ReadAllTextAsync(wp) == wide, "Failure replaced old file.");
                try { await QueryExport.WriteAsync(Only(chunk), wp, QueryExportFormat.Json, false); throw new Exception("Unconfirmed overwrite."); }
                catch (IOException) { }
                Require(await File.ReadAllTextAsync(wp) == wide, "Unconfirmed export replaced file.");
                try
                {
                    await QueryExport.WriteAsync(Only(chunk), wp, QueryExportFormat.Json, true,
                        _ => File.WriteAllText(wp, "other edit during export"));
                    throw new Exception("Destination change overwritten.");
                }
                catch (IOException) { }
                Require(await File.ReadAllTextAsync(wp) == "other edit during export", "Concurrent edit lost.");
                await QueryExport.WriteAsync(Only(chunk), wp, QueryExportFormat.Json, true);
                Require((await File.ReadAllTextAsync(wp)).StartsWith("{"), "Explicit overwrite did not complete.");
            }
            Require(!Directory.EnumerateFiles(path).Any(f => f.EndsWith(".data") || f.EndsWith(".index") || f.EndsWith(".tmp")),
                "Temporary files not removed.");
            using (var failedSpool = new QueryResultSpool(path))
            using (var cancelled = new CancellationTokenSource())
            {
                await failedSpool.AppendAsync(chunk);
                cancelled.Cancel();
                try { await failedSpool.AppendAsync(other, cancelled.Token); throw new Exception("Cancelled page accepted."); }
                catch (OperationCanceledException) { }
                try { await failedSpool.CompleteAsync(); throw new Exception("Failed cache sealed."); }
                catch (InvalidOperationException) { }
            }
            // One million synthetic rows, no per-page in-memory index: only retain the current 200 rows.
            using var massive = new QueryResultSpool(path);
            for (int i = 0; i < 5000; i++)
            {
                var page = new QueryResultPage(["v"], Enumerable.Range(i * 200, 200)
                    .Select(n => (IReadOnlyList<ResultValue>)[new(ResultValueKind.Number, n.ToString())]));
                await massive.AppendAsync(new(0, "million", [], false, page));
            }
            await massive.CompleteAsync();
            Require(massive.RowCount == 1_000_000 && massive.PageCount == 5000 &&
                (await massive.ReadPageAsync(4999)).Page.GetValue(199,0).Value == "999999" &&
                (await massive.ReadPageAsync(2500)).Page.GetValue(0,0).Value == "500000", "Million-row random page access");
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    private static async IAsyncEnumerable<QueryStreamChunk> Two(QueryStreamChunk first,QueryStreamChunk second)
    {yield return first;yield return second;await Task.CompletedTask;}

    private static async IAsyncEnumerable<QueryStreamChunk> Only(QueryStreamChunk c)
    { yield return c; await Task.CompletedTask; }

    private static async IAsyncEnumerable<QueryStreamChunk> Failing(QueryStreamChunk c)
    { yield return c; await Task.Yield(); throw new InvalidDataException("Source truncated."); }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("Export smoke: " + message); }
}
