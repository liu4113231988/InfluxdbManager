using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;
using AwAUI.Themes.Fluent;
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
        var original=Reactive.CurrentThreadDispatcher;
        var platform=new HeadlessPlatform();var options=new WindowOptions{Size=new Size(1280,800)};
        var window=(HeadlessWindow)platform.CreateWindow(options);
        using var host=new UIHost(window,new SoftwareRenderBackend(),new TestTextEngine(BasicTextShaper.Instance,2048),platform.Dispatcher,platform.HeadlessSettings,options);
        host.UseFluentTheme();var root=host.Root;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        void Frame(){for(int i=0;i<2;i++){platform.RunFrame();host.RunFrame();}}
        void ClickFrame(string id){Click(root,id);Frame();}
        void WaitLayout(string label)
        {
            while(!root.RootElement.TextContent.Contains(label,StringComparison.Ordinal))
            {timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(2);}
            Frame();
        }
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
                Require(request.Contains("LIMIT 100000")&&request.Contains("chunk_size=200"),"Normal query lost SQL limit or streaming.");
                Interlocked.Increment(ref queries);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"u8.ToArray(),timeout.Token);
                for(int i=0;i<500;i++)
                {
                    string values=string.Join(",",Enumerable.Range(i*200+1,200).Select(r=>$"[\"2026-12-26T00:00:00.000000001Z\",\"sensor\",{r}]"));
                    string chunk="{\"results\":[{\"series\":[{\"name\":\"INDEX\",\"columns\":[\"time\",\"tag\",\"value\"],\"values\":["+values+"],\"partial\":"+(i<499?"true":"false")+"}]}]}\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(chunk),timeout.Token);
                }
            }
        }
        try
        {
            host.Mount(new MainPage(store,()=>new QueryResultSpool(Path.Combine(dir,"cache"))));Frame();
            ClickFrame("new");Set(root,"name","Large result fixture");Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");Set(root,"database","db");
            ClickFrame("open-query");WaitLayout("测量列表：1 项");
            long memoryBefore=GC.GetTotalMemory(true);
            var timer=Stopwatch.StartNew();
            Set(root,"sql-editor","SELECT * FROM INDEX LIMIT 100000");ClickFrame("run-current");
            WaitLayout($"查询完成：1 个结果集 / {100000:N0} 行");
            double queryMs=timer.Elapsed.TotalMilliseconds;long memoryAfter=GC.GetTotalMemory(true);
            long cacheBytes=Directory.EnumerateFiles(Path.Combine(dir,"cache")).Sum(p=>new FileInfo(p).Length);
            Require(FindOrNull(root.RootElement,"result-set-next") is null&&FindOrNull(root.RootElement,"stream-page-0") is null&&
                Find(root.RootElement,"result-set-label").TextContent.Contains("INDEX"),"Transport chunks were exposed as multiple result sets.");
            Set(root,"disk-jump","500");ClickFrame("disk-go");WaitLayout("第 500 / 500 页");
            Require(Find(root.RootElement,"result-row-0").TextContent.Contains("99801")&&Find(root.RootElement,"result-0-2").TextContent=="99801","Jump to last page lost global row numbers or data.");
            ClickFrame("prev-rows");WaitLayout("第 499 / 500 页");
            Require(Find(root.RootElement,"result-175-2").TextContent=="99776","Previous row window didn't cross transport page.");
            ClickFrame("next-rows");WaitLayout("第 500 / 500 页");
            for(int i=0;i<7;i++)ClickFrame("next-rows");
            Require(Find(root.RootElement,"result-row-199").TextContent.Contains("100000")&&Find(root.RootElement,"result-199-2").TextContent=="100000","Last row of LIMIT 100000 missing.");
            ClickFrame("page-size-100");Require(Find(root.RootElement,"logical-page-number").TextContent.Contains("1,000"),"Page size 100 ineffective.");
            Set(root,"disk-jump","1000");ClickFrame("disk-go");WaitLayout("第 1,000 / 1,000 页");
            Require(Find(root.RootElement,"result-100-2").TextContent=="99901","Logical page must split physical chunk correctly.");
            ClickFrame("select-batch-rows");Require(root.RootElement.TextContent.Contains("已选 100 行"),"Logical page selection selected physical chunk.");
            ClickFrame("clear-selected-rows");
            ClickFrame("page-size-100000");
            Require(Find(root.RootElement,"logical-page-number").TextContent.Contains("第 1 / 1 页"),"100,000 rows must fit one logical page.");
            var times=new List<double>();
            foreach(int row in new[]{1,50001,99976,207,65001,100000,101,90001,1,100000})
            {
                timer.Restart();Set(root,"result-row-jump",row.ToString());ClickFrame("result-row-go");
                string cell="result-"+((row-1)%200)+"-2";
                while(FindOrNull(root.RootElement,cell)?.TextContent!=row.ToString())
                {timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(2);}
                Frame();times.Add(timer.Elapsed.TotalMilliseconds);
                Require(Walk(Find(root.RootElement,"result-grid")).Count(e=>e.Id?.StartsWith("result-row-",StringComparison.Ordinal)==true)<=25,"Page size materialized excess visual rows.");
            }
            ClickFrame("select-batch-rows");
            Require(root.RootElement.TextContent.Contains("本页超过 10000 行选择上限")&&root.RootElement.TextContent.Contains("已选 0 行"),"100k page selection exceeded safety bound.");
            Require(queries==1,"Paging re-executed the query.");
            var nav=Find(root.RootElement,"logical-result-navigation").GetBoundingClientRect();
            var grid=Find(root.RootElement,"result-grid").GetBoundingClientRect();
            Require(nav.Height>0&&grid.Height>=59,"Result pagination collapsed the grid.");
            window.Resize(new Size(920,660),1);Frame();
            Require(Find(root.RootElement,"result-grid").GetBoundingClientRect().Height>=59,"100k page clipped grid at minimum size.");
            times.Sort();
            Console.WriteLine($"RESULT_BENCH rows=100000 columns=3 chunks=500 query_ms={queryMs:F1} jump_median_ms={times[times.Count/2]:F1} jump_max_ms={times[^1]:F1} retained_managed_delta={memoryAfter-memoryBefore} cache_bytes={cacheBytes} rendered_rows<=25 queries={queries}");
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
