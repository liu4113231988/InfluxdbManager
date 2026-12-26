using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;
namespace InfluxdbManager.App;
internal static partial class ConnectionUiSmoke
{
    internal static void VerifyEditorAndResults()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-editor-ui-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var store=ConnectionStore.ForSmokeTests(Path.Combine(dir,"config","connections.json"));
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var requests=new ConcurrentQueue<string>();var server=ServeEditorAsync(listener,requests,timeout.Token);
        string export=Path.Combine(dir,"selection.json");
        try
        {
            root.Mount(new MainPage(store,exportPicker:(_,_)=>Task.FromResult<string?>(export)));root.RunUntilIdle();
            Click(root,"new");Set(root,"name","editor fixture");Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/editor");
            Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Click(root,"db-db");WaitFor(root,dispatcher,timeout.Token,"测量列表：2 项");Click(root,"measurement-m");
            string TextValue()=>((InputElement)Find(root.RootElement,"sql-editor")).Value;
            void Caret(int a,int b){var input=(InputElement)Find(root.RootElement,"sql-editor");Require(input.Focus(),"Editor focus failed.");input.SetSelectionRange(a,b);root.RunUntilIdle();}
            void Key(PhysicalKey key,KeyModifiers modifiers,string logical)
            {
                var raw=new RawKeyEvent(RawKeyEventType.Down,key,modifiers,false,0,TimeSpan.Zero,logical);
                root.Input.DispatchKey(raw,logical);root.RunUntilIdle();dispatcher.Drain();root.RunUntilIdle();
            }
            Set(root,"sql-editor","select value from m");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).HighlightSpans?.Count>=2,"Inline editor highlight missing.");
            Caret(0,0);Key(PhysicalKey.KeyF,KeyModifiers.Control|KeyModifiers.Shift,"f");
            Require(TextValue().StartsWith("SELECT")&&TextValue().Contains("\nfrom"),"Shortcut format failed.");
            Caret(0,TextValue().Length);Key(PhysicalKey.Slash,KeyModifiers.Control,"/");
            Require(TextValue().StartsWith("--"),"Shortcut comment failed.");
            Caret(0,TextValue().Length);Key(PhysicalKey.Slash,KeyModifiers.Control,"/");
            Require(!TextValue().StartsWith("--"),"Shortcut uncomment failed.");
            Caret(0,0);Key(PhysicalKey.KeyZ,KeyModifiers.Control,"z");Require(TextValue().StartsWith("--"),"Shortcut undo failed.");
            Caret(0,0);Key(PhysicalKey.KeyY,KeyModifiers.Control,"y");Require(!TextValue().StartsWith("--"),"Shortcut redo failed.");
            Set(root,"sql-editor","SELECT * FROM pu");Caret(TextValue().Length,TextValue().Length);
            Key(PhysicalKey.Space,KeyModifiers.Control," ");Require(FindOrNull(root.RootElement,"editor-suggestion-0") is not null,"Completion popup missing.");
            Click(root,"editor-suggestion-0");Require(TextValue()=="SELECT * FROM \"pump\"","Completion inserted wrong range.");
            Set(root,"sql-editor","SELECT value FROM m; -- comment\nSELECT count(value) FROM m");
            Caret(0,19);Key(PhysicalKey.Enter,KeyModifiers.Control,"Enter");
            WaitFor(root,dispatcher,timeout.Token,"查询完成：1 个结果集 / 1 行");
            Require(requests.Count(q=>q.StartsWith("SELECT "))==1,"Current/selected run sent extra queries.");
            Click(root,"run-sql");WaitFor(root,dispatcher,timeout.Token,"查询完成：2 个结果集 / 2 行");
            Require(requests.Count(q=>q.StartsWith("SELECT "))==3,"All document did not execute both statements.");
            Click(root,"result-row-0");Click(root,"result-set-next");WaitFor(root,dispatcher,timeout.Token,"结果集 2 / 2");Click(root,"result-row-0");
            Click(root,"result-sort-1");Require(Find(root.RootElement,"result-sort-1").TextContent.Contains("▲"),"Sort action did not update direction.");
            Click(root,"result-0-1");Click(root,"show-full-cell");Require(((InputElement)Find(root.RootElement,"result-full-value")).ReadOnly,"Full value viewer is not read-only.");
            Require(root.RootElement.TextContent.Contains("已选 2 行"),"Multi-batch row selection lost.");
            Click(root,"time-mode-EpochNanoseconds");
            Require(Find(root.RootElement,"result-0-0").TextContent.Contains("1798243200123456789"),"Time display precision failed.");
            Click(root,"export-selected-json");WaitFor(root,dispatcher,timeout.Token,"所选行导出完成：2 批 / 2 行");
            using(var json=JsonDocument.Parse(File.ReadAllBytes(export)))
            {
                var chunks=json.RootElement.GetProperty("chunks");
                Require(chunks.GetArrayLength()==2&&chunks[1].GetProperty("statement_id").GetInt32()==1&&
                    chunks[1].GetProperty("rows")[0][0].GetString()=="2026-12-26T00:00:00.123456789Z","Selected export lost identity/raw time.");
            }
            Require(requests.Count(q=>q.StartsWith("SELECT "))==3,"Selected export reran query.");
            // A current-statement preview must export captured rows, not the
            // other statement still present in the editor.
            Caret(0,19);Click(root,"preview-stream-current");
            WaitFor(root,dispatcher,timeout.Token,"流式查询完成：1 批 / 1 行");
            Require(requests.Count(q=>q.StartsWith("SELECT "))==4,"Preview current executed wrong number of queries.");
            Click(root,"export-json");WaitFor(root,dispatcher,timeout.Token,"预览导出完成：1 批 / 1 行");
            using(var captured=JsonDocument.Parse(File.ReadAllBytes(export)))
                Require(captured.RootElement.GetProperty("chunks").GetArrayLength()==1&&captured.RootElement.GetProperty("chunks")[0].GetProperty("columns")[1].GetString()=="value","Preview export included other statements.");
            Require(requests.Count(q=>q.StartsWith("SELECT "))==4,"Preview export re-executed SQL.");
            Click(root,"editor-history");Require(FindOrNull(root.RootElement,"editor-history-0") is not null,"History not recorded.");
            Click(root,"editor-search");Set(root,"editor-find","count");Click(root,"editor-find-next");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).SelectedText=="count","Find selection failed.");
            Set(root,"editor-replace","mean");Click(root,"editor-replace-one");
            Require(TextValue().Contains("mean(value)")&&!root.RootElement.TextContent.Contains("已选 2 行"),"Replace failed or old result selection retained.");
            Click(root,"close-session");
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(timeout.IsCancellationRequested){}
            Directory.Delete(dir,true);
        }
    }
    private static async Task ServeEditorAsync(TcpListener listener,ConcurrentQueue<string> requests,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            using var client=await listener.AcceptTcpClientAsync(token);await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");
            while(!string.IsNullOrEmpty(await reader.ReadLineAsync(token))){}
            Require(first.StartsWith("GET /editor/query?"),"Editor sent non-GET/wrong route.");
            int at=first.IndexOf("q=",StringComparison.Ordinal);
            Require(at>=0,"Missing query");
            string sql=first[(at+2)..first.LastIndexOf(" HTTP/",StringComparison.Ordinal)];requests.Enqueue(sql);
            string response=sql switch
            {
                "SHOW DATABASES"=>"""{"results":[{"series":[{"columns":["name"],"values":[["db"]]}]}]}""",
                "SHOW MEASUREMENTS LIMIT 200"=>"""{"results":[{"series":[{"columns":["name"],"values":[["m"],["pump"]]}]}]}""",
                "SHOW FIELD KEYS FROM \"m\" LIMIT 200"=>"""{"results":[{"series":[{"columns":["fieldKey","fieldType"],"values":[["value","integer"]]}]}]}""",
                "SHOW TAG KEYS FROM \"m\" LIMIT 200"=>"""{"results":[{"series":[{"columns":["tagKey"],"values":[["site"]]}]}]}""",
                "SELECT value FROM m"=>"""{"results":[{"series":[{"name":"m","columns":["time","value"],"values":[["2026-12-26T00:00:00.123456789Z",9007199254740993]]}]}]}""",
                "SELECT count(value) FROM m"=>"""{"results":[{"series":[{"name":"m","columns":["time","count"],"values":[["2026-12-26T00:00:00.123456789Z",1]]}]}]}""",
                _=>throw new InvalidOperationException("Unexpected editor query: "+sql)
            };
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response)}\r\nConnection: close\r\n\r\n{response}"),token);
        }
    }
}
