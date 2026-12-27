using AwAUI;
using AwAUI.Platform;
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
    internal static void VerifyTreeBranches()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-tree-"+Guid.NewGuid().ToString("N"));
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var requests=new ConcurrentQueue<string>();
        var server=ServeTreeBranches(listener,requests,timeout.Token);
        try
        {
            root.Mount(new MainPage(ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"))));root.RunUntilIdle();
            Click(root,"new");Set(root,"name","tree fixture");Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/tree");
            Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"数据库列表：6 项");
            Click(root,"db-a");WaitFor(root,dispatcher,timeout.Token,"测量列表：2 项");
            Click(root,"measurement-m");Set(root,"sql-editor","SELECT value FROM m");Click(root,"run-sql");
            WaitFor(root,dispatcher,timeout.Token,"查询完成：1 个结果集 / 1 行");
            string Value(string id)=>((InputElement)Find(root.RootElement,id)).Value;
            void RequireOriginal()=>Require(Value("query-db")=="a"&&Value("query-measurement")=="m"&&Value("sql-editor")=="SELECT value FROM m"&&Find(root.RootElement,"result-0-1").TextContent=="42","Tree browsing altered current query document.");

            Click(root,"tree-disclose-b");WaitFor(root,dispatcher,timeout.Token,"测量列表：200 项");RequireOriginal();
            var duplicate="branch-measurement-62-6D";
            Require(FindOrNull(root.RootElement,"measurement-m") is not null&&FindOrNull(root.RootElement,duplicate) is not null,"Two open databases lost duplicate measurement identity.");
            Click(root,"tree-next-b");WaitFor(root,dispatcher,timeout.Token,"偏移 200");RequireOriginal();
            Require(FindOrNull(root.RootElement,"branch-measurement-62-7461696C") is not null&&FindOrNull(root.RootElement,duplicate) is null,"B page was not independently replaced.");
            Click(root,"tree-prev-b");WaitFor(root,dispatcher,timeout.Token,"偏移 0");RequireOriginal();
            // Search in B without binding the existing A query or changing B's cached page.
            ObjectClick(root,"db-b","SearchMeasurements");
            Set(root,"measurement-search-term","tail");Click(root,"measurement-search-run");
            WaitFor(root,dispatcher,timeout.Token,"查找结果：1 项");RequireOriginal();
            Require(FindOrNull(root.RootElement,"branch-measurement-62-7461696C") is null,"Search replaced cached tree page.");
            Click(root,"measurement-search-result-0");Set(root,"measurement-search-term","missing");
            Require(FindOrNull(root.RootElement,"measurement-search-open") is null,"Editing search retained stale result action.");
            Click(root,"measurement-search-run");WaitFor(root,dispatcher,timeout.Token,"查找结果：0 项");
            Set(root,"measurement-search-term","tail");Click(root,"measurement-search-run");WaitFor(root,dispatcher,timeout.Token,"查找结果：1 项");
            Click(root,"measurement-search-result-0");Click(root,"measurement-search-open");
            Require(Value("query-db")=="b"&&Value("query-measurement")=="tail"&&Value("sql-editor").Contains("SELECT * FROM \"tail\""),"Search did not open a new query for exact database and measurement.");
            Click(root,"query-tab-1");RequireOriginal();Click(root,"query-tab-close-2");
            ObjectClick(root,"db-a","SearchMeasurements");Set(root,"measurement-search-term","x; DROP DATABASE a");
            Require(Find(root.RootElement,"measurement-search-run").IsDisabled,"Unsafe search term enabled.");
            Click(root,"back-to-query");RequireOriginal();
            Set(root,"tree-filter","aonly");Click(root,"tree-search-measurements");WaitFor(root,dispatcher,timeout.Token,"查找结果：1 项");
            Require(Find(root.RootElement,"measurement-search-result-0").TextContent=="aonly","Tree search shortcut did not use current keyword.");
            Click(root,"back-to-query");Set(root,"tree-filter","");RequireOriginal();
            Click(root,"menu-search-measurements");AssertSingleDialogHeading(root,"查找测量");Click(root,"back-to-query");
            Console.WriteLine("MEASUREMENT_SEARCH: server lookup beyond loaded page, query target pinned, stale selection cleared, no unintended SELECT.");
            int count=requests.Count;Click(root,"tree-disclose-b");Require(FindOrNull(root.RootElement,duplicate) is null,"Collapse failed.");Click(root,"tree-disclose-b");
            Require(requests.Count==count&&FindOrNull(root.RootElement,duplicate) is not null,"Reopen unnecessarily queried or lost cached branch.");
            ObjectClick(root,"db-b","Refresh");WaitFor(root,dispatcher,timeout.Token,"测量列表：200 项");RequireOriginal();
            ObjectClick(root,duplicate,"NewQuery");Require(Value("query-db")=="b"&&Value("sql-editor").Contains("SELECT * FROM \"m\""),"New query used wrong duplicate measurement database.");
            Require(FindOrNull(root.RootElement,"branch-measurement-61-6D") is not null,"Tab switch collapsed other branch.");
            Click(root,"query-tab-1");RequireOriginal();Click(root,"query-tab-close-3");
            // Opening a destructive menu on another database must use its verified
            // branch identity, never a duplicate-name measurement in current A.
            OpenObjectMenu(root,duplicate);Require(!ObjectMenuItem(root,"DropMeasurement").IsDisabled,"Verified B measurement unavailable.");
            // Dismiss without mutation; continue browsing, don't bind a different query.
            root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down,PhysicalKey.Escape,KeyModifiers.None,false,0,TimeSpan.Zero,"Escape"),"Escape");root.RunUntilIdle();RequireOriginal();
            Click(root,"tree-disclose-c");WaitFor(root,dispatcher,timeout.Token,"测量列表：0 项");
            Click(root,"tree-disclose-d");WaitFor(root,dispatcher,timeout.Token,"测量列表：0 项");
            count=requests.Count;Click(root,"tree-disclose-e");Require(root.RootElement.TextContent.Contains("最多同时展开 4 个数据库")&&requests.Count==count,"Expanded branch cap failed.");
            Click(root,"tree-disclose-c");Click(root,"tree-disclose-e");WaitFor(root,dispatcher,timeout.Token,"测量列表：0 项");
            RequireOriginal();
            // Refresh database list drops obsolete tree branches without rerunning SELECT.
            ObjectClick(root,SessionIds(root).Single(),"Refresh");WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Require(FindOrNull(root.RootElement,"db-b") is null&&FindOrNull(root.RootElement,duplicate) is null,"Removed database retained a branch.");
            RequireOriginal();Require(requests.Count(x=>x.Contains("q=SELECT"))==1,"Tree browsing sent an unintended SELECT.");
            Click(root,"close-session");
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException)when(timeout.IsCancellationRequested){}
            if(Directory.Exists(dir))Directory.Delete(dir,true);
        }
    }

    private static async Task ServeTreeBranches(TcpListener listener,ConcurrentQueue<string> requests,CancellationToken token)
    {
        int lists=0;
        static string Page(IEnumerable<string> names)=>"{\"results\":[{\"series\":[{\"columns\":[\"name\"],\"values\":["+string.Join(",",names.Select(n=>"[\""+n+"\"]"))+"]}]}]}";
        while(!token.IsCancellationRequested)
        {
            using var client=await listener.AcceptTcpClientAsync(token);await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");
            while(!string.IsNullOrEmpty(await reader.ReadLineAsync(token))){}
            Require(first.StartsWith("GET /tree/query?",StringComparison.Ordinal),"Tree sent a non-read request.");requests.Enqueue(first);
            string response;
            if(first.Contains("q=SHOW DATABASES"))response=Page(++lists==1?["a","b","c","d","e","f"]:["a"]);
            else if(first.Contains("db=b&q=SHOW MEASUREMENTS WITH MEASUREMENT =~ /(?i)tail/ LIMIT 200"))response=Page(["tail"]);
            else if(first.Contains("db=b&q=SHOW MEASUREMENTS WITH MEASUREMENT =~ /(?i)missing/ LIMIT 200"))response=Page([]);
            else if(first.Contains("db=a&q=SHOW MEASUREMENTS WITH MEASUREMENT =~ /(?i)aonly/ LIMIT 200"))response=Page(["aonly"]);
            else if(first.Contains("db=a&q=SHOW MEASUREMENTS"))response=Page(["m","aonly"]);
            else if(first.Contains("db=b&q=SHOW MEASUREMENTS"))
                response=first.Contains("OFFSET 200")?Page(["tail"]):Page(new[]{"m"}.Concat(Enumerable.Range(0,199).Select(n=>"b"+n)));
            else if(first.Contains("q=SHOW MEASUREMENTS"))response=Page([]);
            else if(first.Contains("db=a&")&&first.Contains("q=SELECT value FROM m"))response="""{"results":[{"series":[{"name":"m","columns":["time","value"],"values":[["2026-12-26T00:00:00Z",42]]}]}]}""";
            else throw new InvalidOperationException("Unexpected tree query: "+first);
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response)}\r\nConnection: close\r\n\r\n{response}"),token);
        }
    }
}
