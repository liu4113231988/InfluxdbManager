using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal static partial class ConnectionUiSmoke
{
    internal static void VerifyLargeLogicalResult()
    {
        var dir=Path.Combine(Path.GetTempPath(),"influx-logical-result-"+Guid.NewGuid().ToString("N"));
        var store=ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"));
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int queries=0;
        var server=Serve();
        async Task Serve()
        {
            for(int k=0;k<2;k++)
            {
                using var client=await listener.AcceptTcpClientAsync(timeout.Token);
                await using var stream=client.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
                string request=Uri.UnescapeDataString(await reader.ReadLineAsync(timeout.Token)??"");
                while(!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))){}
                if(k==0)
                {
                    const string metadata="""{"results":[{"series":[{"columns":["name"],"values":[["INDEX"]]}]}]}""";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {metadata.Length}\r\nConnection: close\r\n\r\n{metadata}"),timeout.Token);continue;
                }
                Require(request.Contains("LIMIT 20000")&&request.Contains("chunk_size=200"),"Normal query lost SQL limit or streaming.");
                Interlocked.Increment(ref queries);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"u8.ToArray(),timeout.Token);
                for(int i=0;i<100;i++)
                {
                    string values=string.Join(",",Enumerable.Range(i*200+1,200).Select(r=>$"[\"2026-12-26T00:00:00.000000001Z\",\"sensor\",{r}]"));
                    string chunk="{\"results\":[{\"series\":[{\"name\":\"INDEX\",\"columns\":[\"time\",\"tag\",\"value\"],\"values\":["+values+"],\"partial\":"+(i<99?"true":"false")+"}]}]}\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(chunk),timeout.Token);
                }
            }
        }
        try
        {
            root.Mount(new MainPage(store,()=>new QueryResultSpool(Path.Combine(dir,"cache"))));root.RunUntilIdle();
            Click(root,"new");Set(root,"name","Large result fixture");Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");Set(root,"database","db");
            Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Set(root,"sql-editor","SELECT * FROM INDEX LIMIT 20000");Click(root,"run-current");
            WaitFor(root,dispatcher,timeout.Token,$"查询完成：1 个结果集 / {20000:N0} 行");
            Require(FindOrNull(root.RootElement,"result-set-next") is null&&FindOrNull(root.RootElement,"stream-page-0") is null&&
                Find(root.RootElement,"result-set-label").TextContent.Contains("INDEX"),"Transport chunks were exposed as multiple result sets.");
            Set(root,"disk-jump","100");Click(root,"disk-go");WaitFor(root,dispatcher,timeout.Token,"第 100 / 100 页");
            Require(Find(root.RootElement,"result-row-0").TextContent.Contains("19801")&&Find(root.RootElement,"result-0-2").TextContent=="19801","Jump to last page lost global row numbers or data.");
            Click(root,"prev-rows");WaitFor(root,dispatcher,timeout.Token,"第 99 / 100 页");
            Require(Find(root.RootElement,"result-175-2").TextContent=="19776","Previous row window didn't cross transport page.");
            Click(root,"next-rows");WaitFor(root,dispatcher,timeout.Token,"第 100 / 100 页");
            for(int i=0;i<7;i++)Click(root,"next-rows");
            Require(Find(root.RootElement,"result-row-199").TextContent.Contains("20000")&&Find(root.RootElement,"result-199-2").TextContent=="20000","Last row of LIMIT 20000 missing.");
            Require(queries==1,"Paging re-executed the query.");
            server.GetAwaiter().GetResult();
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException)when(timeout.IsCancellationRequested){}
            if(Directory.Exists(dir))Directory.Delete(dir,true);
        }
    }
}
