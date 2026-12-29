using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal static partial class ConnectionUiSmoke
{
    private static void AssertSingleDialogHeading(UIRoot root,string title)
    {
        var frame=Walk(root.RootElement).Single(e=>e.Classes.Contains("app-dialog-frame"));
        var heading=Walk(frame).Single(e=>e.Classes.Contains("app-dialog-title"));
        Require(heading.TextContent==title,"Unexpected modal header: "+heading.TextContent);
        var content=Walk(frame).Where(e=>e.Classes.Contains("section")).Select(e=>e.TextContent).ToArray();
        Require(!content.Any(t=>t.StartsWith(title,StringComparison.Ordinal)),"Repeated modal heading: "+title);
    }

    internal static void VerifyAdvancedManagement()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-advanced-ui-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var posts=new ConcurrentQueue<string>();
        var server=ServeAdvancedAsync(listener,posts,timeout.Token);
        try
        {
            root.Mount(new MainPage(ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"))));root.RunUntilIdle();
            Click(root,"new");Set(root,"name","advanced fixture");Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/advanced");
            Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Click(root,"db-a");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Click(root,"measurement-m");ObjectClick(root,"db-a","ManageSeries");
            AssertSingleDialogHeading(root,"Series 浏览与管理");
            Require(!Find(root.RootElement,"series-key").IsDisabled&&((InputElement)Find(root.RootElement,"series-measurement")).Value=="","Database-node Series dialog disables tag input or inherits stale measurement.");
            Set(root,"series-measurement","m");
            Set(root,"series-key","site");Set(root,"series-value","alpha");
            Click(root,"series-filter");WaitFor(root,dispatcher,timeout.Token,"Series 匹配结果：1 项");
            Click(root,"back-to-query");ObjectClick(root,"measurement-m","ManageSeries");
            Require(((InputElement)Find(root.RootElement,"series-measurement")).Value=="m","Measurement entry did not seed explicit target.");
            Require(FindOrNull(root.RootElement,"cq-load") is null&&FindOrNull(root.RootElement,"backfill-start") is null,"Series dialog contains unrelated forms.");
            Click(root,"series-db");WaitFor(root,dispatcher,timeout.Token,"库级 Series（只读）：1 项");
            Require(!Find(root.RootElement,"series-virtual-row-0").Classes.Contains("series-virtual-row-selectable"),"Database-wide browse exposed exact-delete selection.");
            Click(root,"series-drop-filtered");Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Database-wide drop enabled.");
            Set(root,"series-key","site");Set(root,"series-value","alpha");
            Click(root,"series-filter");WaitFor(root,dispatcher,timeout.Token,"Series 匹配结果：1 项");
            Set(root,"series-value","beta");Click(root,"series-drop-filtered");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Changed filter retained confirmation.");
            Click(root,"series-filter");WaitFor(root,dispatcher,timeout.Token,"Series 匹配结果：1 项");
            Click(root,"series-drop-filtered");
            Require(root.RootElement.TextContent.Contains("WHERE \"site\" = 'beta'"),"Filtered delete confirmation stale.");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null&&FindOrNull(root.RootElement,"manage-confirm-name") is null,"Filtered delete lacked click-to-confirm modal.");
            Click(root,"manage-cancel");Require(posts.IsEmpty,"Cancelling delete submitted a mutation.");
            Click(root,"series-drop-filtered");Click(root,"manage-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器已确认命令成功");
            Require(posts.Count==1&&posts.First().Contains("WHERE \"site\" = 'beta'"),"Wrong filtered POST.");

            // Exact single-series deletion selected from the filtered result list.
            Set(root,"series-key","site");Set(root,"series-value","alpha");
            Click(root,"series-filter");WaitFor(root,dispatcher,timeout.Token,"Series 匹配结果：1 项");
            Require(Find(root.RootElement,"series-virtual-row-0").Classes.Contains("series-virtual-row-selectable"),"Filtered Series row was not selectable.");
            Require(Find(root.RootElement,"series-drop-key").IsDisabled,"Exact deletion enabled without a selected row.");
            Click(root,"series-virtual-row-0");
            Require(!Find(root.RootElement,"series-drop-key").IsDisabled,"Selecting a Series row did not enable exact deletion.");
            Click(root,"series-drop-key");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null&&
                root.RootElement.TextContent.Contains("WHERE \"site\" = 'alpha' AND \"zone\" = 'x'"),"Exact Series confirmation lost the full key.");
            Click(root,"manage-confirm");
            WaitFor(root,dispatcher,timeout.Token,"所选 Series 的标签条件还匹配其他 Series");
            Require(posts.Count==1&&Find(root.RootElement,"status-indicator").Classes.Contains("status-error"),"Ambiguous Series produced a POST or omitted the error tone.");
            Click(root,"series-filter");WaitFor(root,dispatcher,timeout.Token,"Series 匹配结果：1 项");
            Require(Find(root.RootElement,"series-drop-key").IsDisabled,"Reload reselected the old Series.");
            Click(root,"series-virtual-row-0");Click(root,"series-drop-key");Click(root,"manage-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器已确认命令成功");
            Require(posts.Count==2&&posts.Last().Contains("q=DROP SERIES FROM \"m\" WHERE \"site\" = 'alpha' AND \"zone\" = 'x'&db=a"),"Exact Series POST wrong.");

            Click(root,"back-to-query");Click(root,"menu-manage-cq");WaitFor(root,dispatcher,timeout.Token,"连续查询：2 项");
            AssertSingleDialogHeading(root,"连续查询（CQ）");
            Require(FindOrNull(root.RootElement,"series-filter") is null&&FindOrNull(root.RootElement,"backfill-start") is null,"CQ dialog contains unrelated forms.");
            Require(FindOrNull(root.RootElement,"cq-other") is null,"Cross-database CQ leaked.");
            Click(root,"cq-my_cq");Require(root.RootElement.TextContent.Contains("stored query")&&Find(root.RootElement,"cq-use-backfill").IsDisabled,"Unsupported CQ definition should be visible but not reusable.");
            Set(root,"rollup-source","m");Set(root,"rollup-field","value");Set(root,"rollup-target","rollup");
            Click(root,"rollup-field-add");Set(root,"rollup-extra-field-0","quality");Set(root,"rollup-extra-output-0","value");
            Set(root,"cq-name","new_cq");Click(root,"cq-create");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Duplicate output alias accepted.");
            Set(root,"rollup-extra-output-0","total");
            var trigger=Walk(Find(root.RootElement,"rollup-aggregate-0")).First(e=>e.Classes.Contains("aw-drop-down-button-trigger"));
            root.Input.Click(trigger);root.RunUntilIdle();Click(root,"rollup-extra-agg-0-Sum");
            Click(root,"cq-create");
            Require(root.RootElement.TextContent.Contains("CREATE CONTINUOUS QUERY \"new_cq\" ON \"a\"")&&
                root.RootElement.TextContent.Contains("SUM(\"quality\") AS \"total\""),"Multi-field CQ confirmation not shown.");
            Click(root,"manage-cancel");
            Require(posts.Count==2,"Cancel wrote CQ.");
            Click(root,"cq-reusable_cq");Click(root,"cq-use-backfill");
            AssertSingleDialogHeading(root,"历史数据回填");
            string Value(string id)=>((InputElement)Find(root.RootElement,id)).Value;
            Require(Value("rollup-source")=="m"&&Value("rollup-extra-field-0")=="quality"&&Value("rollup-extra-output-0")=="total"&&
                Value("backfill-start")==""&&Value("backfill-end")==""&&posts.Count==2,"CQ reuse lost typed fields, retained old dates, or wrote data.");
            Set(root,"backfill-start","2023-11-14T22:14:00Z");Set(root,"backfill-end","2023-11-14T22:15:00Z");
            Click(root,"backfill-preview");WaitFor(root,dispatcher,timeout.Token,"当前后端不支持该操作");
            Require(Find(root.RootElement,"backfill-execute").IsDisabled&&posts.Count==2,"Missing preview projection enabled write.");
            Click(root,"backfill-preview");WaitFor(root,dispatcher,timeout.Token,"只读回填预览：1 行");
            Set(root,"rollup-extra-output-0","quality_total");Click(root,"backfill-execute");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Changed aggregate retained preview.");
            Set(root,"rollup-extra-output-0","total");Set(root,"rollup-target","second_rollup");
            Click(root,"backfill-preview");WaitFor(root,dispatcher,timeout.Token,"只读回填预览：1 行");
            Click(root,"backfill-execute");
            Require(root.RootElement.TextContent.Contains("INTO \"a\".\"autogen\".\"second_rollup\"")&&root.RootElement.TextContent.Contains("SUM(\"quality\") AS \"total\""),"Backfill confirmation target or field wrong.");
            Set(root,"manage-confirm-name","second_rollup");Click(root,"manage-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器报告写入 1 行");
            Require(posts.Count==3&&posts.Last().Contains("SUM(\"quality\") AS \"total\" INTO \"a\".\"autogen\".\"second_rollup\""),"Backfill POST not pinned.");
            Click(root,"back-to-query");Click(root,"close-session");
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(timeout.IsCancellationRequested){}
            Directory.Delete(dir,true);
        }
    }

    private static async Task ServeAdvancedAsync(TcpListener listener,ConcurrentQueue<string> posts,CancellationToken token)
    {
        int previews=0,selectedChecks=0;
        while(!token.IsCancellationRequested)
        {
            using var client=await listener.AcceptTcpClientAsync(token);await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");
            int length=0;
            for(var line=await reader.ReadLineAsync(token);!string.IsNullOrEmpty(line);line=await reader.ReadLineAsync(token))
                if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);
            string response;
            if(first=="POST /advanced/query HTTP/1.1")
            {
                var chars=new char[length];int at=0;
                while(at<length){int n=await reader.ReadAsync(chars.AsMemory(at),token);if(n==0)throw new EndOfStreamException();at+=n;}
                var body=Uri.UnescapeDataString(new string(chars).Replace("+"," "));
                Require(body.EndsWith("&db=a"),"Wrong mutation database.");
                posts.Enqueue(body);
                response=body.StartsWith("q=DROP SERIES FROM \"m\" WHERE \"site\" = 'beta'")||
                    body.StartsWith("q=DROP SERIES FROM \"m\" WHERE \"site\" = 'alpha' AND \"zone\" = 'x'") ?
                    """{"results":[{"statement_id":0}]}""" :
                    body.StartsWith("q=SELECT MEAN(\"value\") AS \"value\", SUM(\"quality\") AS \"total\" INTO \"a\".\"autogen\".\"second_rollup\"") ?
                    """{"results":[{"series":[{"name":"result","columns":["time","written"],"values":[["t",1]]}]}]}""" :
                    throw new InvalidOperationException("Unexpected POST: "+body);
            }
            else
            {
                Require(first.StartsWith("GET /advanced/query?"),"Unexpected read path.");
                response=first switch
                {
                    var q when q.Contains("q=SHOW DATABASES")=>"""{"results":[{"series":[{"columns":["name"],"values":[["a"]]}]}]}""",
                    var q when q.Contains("q=SHOW MEASUREMENTS")=>"""{"results":[{"series":[{"columns":["name"],"values":[["m"]]}]}]}""",
                    var q when q.Contains("q=SHOW TAG KEYS FROM \"m\"")=>"""{"results":[{"series":[{"columns":["tagKey"],"values":[["site"],["zone"]]}]}]}""",
                    var q when q.Contains("q=SHOW SERIES LIMIT 5000")=>"""{"results":[{"series":[{"columns":["key"],"values":[["m,site=alpha,zone=x"]]}]}]}""",
                    var q when q.Contains("q=SHOW SERIES FROM \"m\" WHERE \"site\" = 'alpha' AND \"zone\" = 'x' LIMIT 2")&&++selectedChecks==1=>"""{"results":[{"series":[{"columns":["key"],"values":[["m,site=alpha,zone=x"],["m,extra=y,site=alpha,zone=x"]]}]}]}""",
                    var q when q.Contains("q=SHOW SERIES FROM \"m\" WHERE \"site\" = 'alpha' AND \"zone\" = 'x'")=>"""{"results":[{"series":[{"columns":["key"],"values":[["m,site=alpha,zone=x"]]}]}]}""",
                    var q when q.Contains("q=SHOW SERIES FROM \"m\" WHERE \"site\" = 'alpha'")=>"""{"results":[{"series":[{"columns":["key"],"values":[["m,site=alpha,zone=x"]]}]}]}""",
                    var q when q.Contains("q=SHOW SERIES FROM \"m\" WHERE \"site\" = 'beta'")=>"""{"results":[{"series":[{"columns":["key"],"values":[["m,site=beta,zone=y"]]}]}]}""",
                    var q when q.Contains("q=SHOW RETENTION POLICIES ON \"a\"")=>"""{"results":[{"series":[{"columns":["name","duration","replicaN","default"],"values":[["autogen","0s",1,true]]}]}]}""",
                    var q when q.Contains("q=SHOW CONTINUOUS QUERIES")=>"""{"results":[{"series":[{"name":"a","columns":["name","query"],"values":[["my_cq","stored query"],["reusable_cq","CREATE CONTINUOUS QUERY reusable_cq ON a BEGIN SELECT mean(value) AS value, sum(quality) AS total INTO a.autogen.rollup FROM a.autogen.m GROUP BY time(1m), * fill(none) END"]]},{"name":"b","columns":["name","query"],"values":[["other","private"]]}]}]}""",
                    var q when q.Contains("q=SELECT MEAN(\"value\") AS \"value\", SUM(\"quality\") AS \"total\" FROM \"a\".\"autogen\".\"m\"")&&!q.Contains(" INTO ")=>++previews==1?"""{"results":[{"series":[{"name":"m","tags":{"site":"x"},"columns":["time","value"],"values":[["t",3]]}]}]}""":"""{"results":[{"series":[{"name":"m","tags":{"site":"x"},"columns":["time","value","total"],"values":[["t",3,30]]}]}]}""",
                    _=>throw new InvalidOperationException("Unexpected GET: "+first)
                };
            }
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response)}\r\nConnection: close\r\n\r\n{response}"),token);
        }
    }
}
