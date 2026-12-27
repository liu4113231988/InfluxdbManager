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
    internal static void VerifyMetadataPaging()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-metadata-ui-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var serverSocket=new TcpListener(IPAddress.Loopback,0);serverSocket.Start();
        var requests=new ConcurrentQueue<string>();
        int repeat=0;
        var server=ServePagedMetadataAsync(serverSocket,requests,()=>Volatile.Read(ref repeat)!=0,timeout.Token);
        string destination=Path.Combine(dir,"meta.csv");
        try
        {
            root.Mount(new MainPage(ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json")),
                exportPicker:(_,_)=>Task.FromResult<string?>(destination)));root.RunUntilIdle();
            Click(root,"new");Set(root,"name","Metadata fixture");
            Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)serverSocket.LocalEndpoint).Port}/metadata");
            Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Click(root,"db-db");WaitFor(root,dispatcher,timeout.Token,"测量列表：2 项");Click(root,"measurement-m");
            ObjectClick(root,"measurement-m","FieldKeys");WaitFor(root,dispatcher,timeout.Token,"字段：200 项");
            Click(root,"metadata-next-page");WaitFor(root,dispatcher,timeout.Token,"字段：5 项");
            Require(Find(root.RootElement,"metadata-grid").TextContent.Contains("field200")&&Find(root.RootElement,"metadata-grid").TextContent.Contains("201"),"Second field page wrong.");
            int before=requests.Count;
            Click(root,"metadata-export-page");WaitFor(root,dispatcher,timeout.Token,"元数据导出完成：1 批 / 5 行");
            Require(requests.Count==before&&File.ReadAllLines(destination).Length==6&&File.ReadAllText(destination).Contains("field204"),"Captured metadata export wrong or re-read.");
            Click(root,"metadata-export-all");WaitFor(root,dispatcher,timeout.Token,"元数据导出完成：2 批 / 205 行");
            Require(File.ReadAllLines(destination).Length==206&&File.ReadAllText(destination).Contains("field000"),"Full metadata export incomplete.");
            byte[] originalExport=File.ReadAllBytes(destination);
            Volatile.Write(ref repeat,1);Click(root,"metadata-export-all");WaitFor(root,dispatcher,timeout.Token,"元数据导出失败");
            Require(originalExport.SequenceEqual(File.ReadAllBytes(destination)),"Repeated metadata page overwrote existing export.");
            Volatile.Write(ref repeat,0);
            Click(root,"metadata-prev-page");WaitFor(root,dispatcher,timeout.Token,"字段：200 项");
            ObjectClick(root,"measurement-m","TagKeys");WaitFor(root,dispatcher,timeout.Token,"标签键：205 项");
            Require(FindOrNull(root.RootElement,"metadata-next-page") is null&&Find(root.RootElement,"metadata-grid").TextContent.Contains("tag000"),"Tag keys did not use virtual directory.");
            Volatile.Write(ref repeat,1);Click(root,"metadata-refresh");WaitFor(root,dispatcher,timeout.Token,"元数据读取失败");
            Require(!Find(root.RootElement,"metadata-grid").TextContent.Contains("tag000"),"Failed directory read retained stale content.");
            Volatile.Write(ref repeat,0);Click(root,"metadata-refresh");WaitFor(root,dispatcher,timeout.Token,"标签键：205 项");
            ObjectClick(root,"measurement-m","TagValues");WaitFor(root,dispatcher,timeout.Token,"标签键：205 项");
            Click(root,"tag-tag000");WaitFor(root,dispatcher,timeout.Token,"标签值：205 项");
            Require(FindOrNull(root.RootElement,"metadata-next-page") is null&&FindOrNull(root.RootElement,"metadata-tag-next") is null&&Find(root.RootElement,"metadata-grid").TextContent.Contains("v000"),"Tag values did not use virtual directory.");
            ObjectClick(root,"measurement-m","Series");WaitFor(root,dispatcher,timeout.Token,"序列：205 项");
            Require(FindOrNull(root.RootElement,"metadata-next-page") is null&&Find(root.RootElement,"metadata-grid").TextContent.Contains("m,site=s000"),"Series virtual directory missing.");
            int seriesRequests=requests.Count;
            Click(root,"metadata-export-all");WaitFor(root,dispatcher,timeout.Token,"元数据导出完成：2 批 / 205 行");
            Require(requests.Count==seriesRequests&&File.ReadAllText(destination).Contains("m,site=s204"),"Series export incomplete or reloaded.");
            ObjectClick(root,"measurement-other","FieldKeys");WaitFor(root,dispatcher,timeout.Token,"字段：1 项");
            Require(Find(root.RootElement,"metadata-prev-page").IsDisabled&&Find(root.RootElement,"metadata-grid").TextContent.Contains("other_field"),"New measurement retained old offset or page.");
            Set(root,"sql-editor","SELECT value FROM other");
            ObjectClick(root,"measurement-m","QueryRetention");WaitFor(root,dispatcher,timeout.Token,"保留策略：2 项");
            Require(Find(root.RootElement,"rp-run").IsDisabled,"RP query enabled without selection.");
            Click(root,"metadata-cell-1-0");
            Click(root,"rp-run");WaitFor(root,dispatcher,timeout.Token,"查询完成：1 个结果集 / 1 行");
            Require(Find(root.RootElement,"result-0-1").TextContent=="72"&&requests.Any(q=>q.Contains("db=db")&&q.Contains(RetentionQuery.Create("rp2","m"))),"RP-qualified query did not use selected policy.");
            Click(root,"query-tab-1");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM other","RP query replaced original editor.");
            Require(requests.All(x=>x.StartsWith("GET ")), "Metadata navigation issued a write.");
        }
        finally
        {
            timeout.Cancel();serverSocket.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException)when(timeout.IsCancellationRequested){}
            Directory.Delete(dir,true);
        }
    }
    private static async Task ServePagedMetadataAsync(TcpListener listener,ConcurrentQueue<string> requests,Func<bool> repeat,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            using var client=await listener.AcceptTcpClientAsync(token);await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");requests.Enqueue(first);
            for(var line=await reader.ReadLineAsync(token);!string.IsNullOrEmpty(line);line=await reader.ReadLineAsync(token)){}
            int offset=first.Contains(" OFFSET 200")&&!repeat()?200:0;
            string Rows(Func<int,string> row)=>string.Join(",",Enumerable.Range(offset,Math.Min(200,205-offset)).Select(row));
            string Page(string columns,string rows)=>"{\"results\":[{\"series\":[{\"columns\":["+columns+"],\"values\":["+rows+"]}]}]}";
            string json=first switch
            {
                var q when q.Contains("SHOW DATABASES")=>Page("\"name\"","[\"db\"]"),
                var q when q.Contains("SHOW MEASUREMENTS")=>Page("\"name\"","[\"m\"],[\"other\"]"),
                var q when q.Contains("SHOW RETENTION POLICIES ON \"db\"")=>Page("\"name\"","[\"autogen\"],[\"rp2\"]"),
                var q when q.Contains(RetentionQuery.Create("rp2","m"))=>"{\"results\":[{\"series\":[{\"name\":\"m\",\"columns\":[\"time\",\"value\"],\"values\":[[\"t\",72]]}]}]}",
                var q when q.Contains("SHOW FIELD KEYS FROM \"other\"")=>Page("\"fieldKey\",\"fieldType\"","[\"other_field\",\"integer\"]"),
                var q when q.Contains("SHOW FIELD KEYS FROM \"m\"")=>Page("\"fieldKey\",\"fieldType\"",Rows(i=>$"[\"field{i:D3}\",\"integer\"]")),
                var q when q.Contains("SHOW TAG KEYS FROM \"m\"")=>Page("\"tagKey\"",Rows(i=>$"[\"tag{i:D3}\"]")),
                var q when q.Contains("SHOW TAG VALUES FROM \"m\" WITH KEY = \"tag000\"")=>Page("\"key\",\"value\"",Rows(i=>$"[\"tag000\",\"v{i:D3}\"]")),
                var q when q.Contains("SHOW SERIES FROM \"m\"")=>Page("\"key\"",string.Join(",",Enumerable.Range(0,205).Select(i=>$"[\"m,site=s{i:D3}\"]"))),
                _=>throw new InvalidOperationException("Unexpected metadata test query: "+first)
            };
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}"),token);
        }
    }
}
