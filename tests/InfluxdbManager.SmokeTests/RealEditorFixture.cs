using InfluxdbManager.Core;
using System.Text.Json;
internal static class RealEditorFixture
{
    internal static async Task VerifyAsync(int port,bool mini)
    {
        string url=$"http://127.0.0.1:{port}";
        using var admin=new InfluxHttpClient(new("fixture",url,UserName:"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        if(!(await admin.ListDatabasesAsync()).Contains("allowed_db"))throw new Exception("Fixture sentinel absent.");
        string db="editor_fixture_"+Guid.NewGuid().ToString("N");
        await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db));
        string dir=Path.Combine(Path.GetTempPath(),"influx-editor-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            using var lp=await PreparedLineProtocol.FromTextAsync(string.Join("\n",Enumerable.Range(0,450).Select(i=>$"series,site={(i%2==0?"alpha":"beta")} value={i}i {1700000000000000000L+i*1000000}")),WritePrecision.Nanoseconds);
            if(!(await admin.WriteLineProtocolAsync(db,"autogen",lp,100)).Complete)throw new Exception("Fixture write failed.");
            var statements=InfluxQlEditor.Prepare("-- comment; DROP\nSELECT value\n FROM \"series\" GROUP BY site; /* comment */ SELECT count(value) FROM \"series\"",true);
            using var spool=new QueryResultSpool(dir);
            var values=new HashSet<string>();int second=0;
            await foreach(var chunk in EditorExecution.ExecuteAsync(admin,db,statements,true,TimeSpan.FromMinutes(1)))
            {
                await spool.AppendAsync(chunk);
                if(chunk.StatementId==0)
                {
                    int col=Array.IndexOf(chunk.Page.Columns.ToArray(),"value");
                    for(int r=0;r<chunk.Page.RowCount;r++)if(!values.Add(chunk.Page.GetValue(r,col).Value!))throw new Exception("Duplicated grouped row.");
                }
                else second+=chunk.Page.RowCount;
            }
            await spool.CompleteAsync();
            if(values.Count!=450||second!=1||spool.RowCount!=451)throw new Exception($"Batch mismatch {values.Count}/{second}/{spool.RowCount}.");
            var stats=await QueryExport.WriteAsync(spool.ReadAllAsync(),Path.Combine(dir,"all.json"),QueryExportFormat.Json);
            var csv=await QueryExport.WriteAsync(spool.ReadAllAsync(),Path.Combine(dir,"all.csv"),QueryExportFormat.Csv);
            using var parsed=JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(dir,"all.json")));
            var chunks=parsed.RootElement.GetProperty("chunks");
            if(stats.Rows!=451||csv.Rows!=451||!chunks.EnumerateArray().Any(c=>c.GetProperty("statement_id").GetInt32()==1))throw new Exception("Multi-statement export missing data.");
            var selected=new SelectionSource(spool,[],[new(0,0),new(spool.PageCount-1,0)]);
            var selectedStats=await QueryExport.WriteAsync(selected.ReadAsync(),Path.Combine(dir,"selected.json"),QueryExportFormat.Json);
            if(selectedStats.Rows!=2)throw new Exception("Selected disk rows lost.");
            Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} 450 grouped rows + second statement, comment normalization, complete disk/JSON/CSV and selection across disk batches.");
        }
        finally{Directory.Delete(dir,true);await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db));}
    }
}
