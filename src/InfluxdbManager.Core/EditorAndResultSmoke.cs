using System.Net;
using System.Text;
using System.Text.Json;

namespace InfluxdbManager.Core;
internal static class EditorAndResultSmoke
{
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> f):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>f(request,token);}
    internal static async Task VerifyAsync()
    {
        string doc="-- note ; DELETE\r\nselect value FROM \"m\" WHERE site='a; DROP' /* ; */;\nSELECT count(value) FROM m WHERE site =~ /x;z/";
        var prepared=InfluxQlEditor.Prepare(doc,true);
        Require(prepared.Count==2&&prepared[0].Query=="select value FROM \"m\" WHERE site='a; DROP'"&&prepared[1].Query.EndsWith("/x;z/"),"Lexer comment/string/regex split.");
        var formatted=InfluxQlEditor.Format(doc);
        var formattedStatements=InfluxQlEditor.Prepare(formatted,true);
        Require(formattedStatements[0].Query.StartsWith("SELECT value")&&formattedStatements[0].Query.EndsWith("'a; DROP'")&&formattedStatements[1].Query.EndsWith("/x;z/"),"Format changed literal semantics.");
        Require(InfluxQlEditor.PrepareCurrent(doc,doc.Length,doc.Length,true).Single().Query.Contains("count"),"Wrong current statement.");
        var commented=InfluxQlEditor.ToggleComment("  SELECT * FROM m\r\n\r\nSELECT count(v) FROM m",0,39);
        Require(commented.Text.Contains("  -- SELECT")&&!commented.Text.Contains("-- \r\n"),"Comment blank/indent handling.");
        var uncommented=InfluxQlEditor.ToggleComment(commented.Text,commented.Start,commented.End);
        Require(!uncommented.Text.Contains("--"),"Uncomment failed.");
        foreach(var bad in new[]{"SELECT * FROM m; DROP DATABASE db","SELECT \"x INTO y\" FROM m","SELECT * FROM \"a\\\".other\"","SELECT * FROM other..m","SELECT * FROM m /* unterminated","SELECT * FROM m /* nested /* */","SELECT 1--2 FROM m"})
        {try{_=InfluxQlEditor.Prepare(bad,true);throw new Exception("Unsafe document admitted: "+bad);}catch(ArgumentException){}}
        var from=InfluxQlEditor.Suggest("SELECT * FROM pu",16,["pump","other"],["value"],["site"],"pump",force:true);
        Require(from.Count==1&&from[0].Insertion=="\"pump\"","FROM completion mismatch.");
        var field=InfluxQlEditor.Suggest("SELECT va FROM pump",9,["pump"],["value"],["site"],"pump",force:true);
        Require(field.Any(x=>x.Insertion=="\"value\""),"Field completion missing.");
        var stale=InfluxQlEditor.Suggest("SELECT va FROM other",9,["pump"],["value"],["site"],"pump",force:true);
        Require(!stale.Any(x=>x.Kind=="字段"),"Stale measurement field leaked.");
        Require(ResultTime.Display(new(ResultValueKind.String,"2026-12-26T00:00:00.123456789Z"),ResultTimeMode.EpochNanoseconds)=="1798243200123456789","Nanosecond display lost precision.");
        Require(ResultTime.Display(new(ResultValueKind.String,"1969-12-31T23:59:59.999999999Z"),ResultTimeMode.EpochNanoseconds)=="-1","Negative timestamp wrong.");
        Require(ResultTime.Display(new(ResultValueKind.String,"2026-12-26T08:00:00.123456789+08:00"),ResultTimeMode.Utc)=="2026-12-26 00:00:00.123456789Z","UTC conversion wrong.");
        // Both ends of the signed nanosecond epoch domain must retain all nine fractional digits.
        Require(ResultTime.Display(new(ResultValueKind.String,"1677-09-21T00:12:43.145224194Z"),ResultTimeMode.EpochNanoseconds)=="-9223372036854775806","Earliest InfluxDB nanosecond timestamp conversion overflowed.");
        Require(ResultTime.Display(new(ResultValueKind.String,"2262-04-11T23:47:16.854775806Z"),ResultTimeMode.EpochNanoseconds)=="9223372036854775806","Latest InfluxDB nanosecond timestamp conversion overflowed.");
        Require(ResultTime.Display(new(ResultValueKind.String,"1677-09-21T08:12:43.145224194+08:00"),ResultTimeMode.Utc)=="1677-09-21 00:12:43.145224194Z","Lower timestamp UTC offset conversion lost value.");
        const string outside="1677-09-21T00:12:43.145224191Z";
        Require(ResultTime.Display(new(ResultValueKind.String,outside),ResultTimeMode.EpochNanoseconds)==outside,"Out-of-domain time must remain raw.");
        int requests=0;
        using var client=new InfluxHttpClient(new("fixture","https://example.invalid","db"),null,false,null,new Handler((request,_) =>
        {
            Require(request.Method==HttpMethod.Get&&request.RequestUri!.Query.StartsWith("?db=db&chunked=true"),"Batch changed protocol/scope.");
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"results":[{"series":[{"name":"m","columns":["time","value","value","missing"],"values":[["2026-12-26T00:00:00.123456789Z",9007199254740993,null]]}]}]}""",Encoding.UTF8,"application/json")});
        }));
        var chunks=new List<QueryStreamChunk>();
        await foreach(var c in EditorExecution.ExecuteAsync(client,"db",prepared,true,TimeSpan.FromSeconds(10)))chunks.Add(c);
        Require(requests==2&&chunks.Select(c=>c.StatementId).SequenceEqual(new[]{0,1}),"Batch result identity.");
        var sortPage=new QueryResultPage(["value"],new[]{new[]{new ResultValue(ResultValueKind.Number,"9007199254740993")},new[]{new ResultValue(ResultValueKind.Number,"9007199254740992")},new[]{new ResultValue(ResultValueKind.Number,"1e-200")},new[]{new ResultValue(ResultValueKind.Number,"-1e100")}});
        Require(ResultSort.Order(sortPage,0,false).SequenceEqual(new[]{3,2,1,0}),"Exact numeric order regressed.");
        var selected=new SelectionSource(null,chunks,[new(1,0),new(0,0)]);
        string json=await selected.ClipboardTextAsync(QueryExportFormat.Json);
        using var parsed=JsonDocument.Parse(json);
        var exported=parsed.RootElement.GetProperty("chunks");
        Require(exported.GetArrayLength()==2&&exported[1].GetProperty("statement_id").GetInt32()==1&&
            exported[1].GetProperty("rows")[0][1].GetRawText()=="9007199254740993"&&exported[0].GetProperty("missing")[0][0].GetInt32()==3,
            "Selected JSON loses statement ID, exact value or missing position.");
        // Prevalidation must happen before any HTTP request, even if the first statement is harmless.
        try
        {
            await foreach(var _ in EditorExecution.ExecuteAsync(client,"db",[new(0,5,"SELECT * FROM m"),new(6,7,"DROP DATABASE db")],true,TimeSpan.FromSeconds(10))){}
            throw new Exception("Unsafe statement executed.");
        }
        catch(ArgumentException){Require(requests==2,"Partial batch executed before validation.");}
    }
    private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
}
