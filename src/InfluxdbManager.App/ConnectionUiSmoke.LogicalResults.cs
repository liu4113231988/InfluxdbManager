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
        Element? Mark(long row)=>Walk(Find(root.RootElement,"result-grid")).FirstOrDefault(e=>e.Id?.StartsWith("result-row-",StringComparison.Ordinal)==true&&e.TextContent.Trim(' ','✓')==row.ToString());
        void WaitRow(long row)
        {
            while(Mark(row)?.Parent is not {} line||line.Children.Count<4||line.Children[3].TextContent!=row.ToString())
            {timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(2);}
            Frame();
        }
        void WaitLayout(string label)
        {
            while(!root.RootElement.TextContent.Contains(label,StringComparison.Ordinal))
            {timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(2);}
            Frame();
        }
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int queries=0;
        var server=Serve();
        var pendingExport=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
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
            host.Mount(new MainPage(store,()=>new QueryResultSpool(Path.Combine(dir,"cache")),(_,ct)=>pendingExport.Task.WaitAsync(ct)));Frame();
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
            Require(Find(root.RootElement,"result-page-size").TextContent.Contains("1,000")&&Find(root.RootElement,"logical-page-number").TextContent.Contains("第 1 / 100 页"),"Default result page must contain 1000 rows.");
            Set(root,"disk-jump","100");ClickFrame("disk-go");WaitLayout("第 100 / 100 页");
            WaitRow(99001);
            Set(root,"disk-jump","99");ClickFrame("disk-go");WaitLayout("第 99 / 100 页");
            WaitRow(98001);
            Set(root,"disk-jump","100");ClickFrame("disk-go");WaitLayout("第 100 / 100 页");
            Set(root,"result-row-jump","100000");ClickFrame("result-row-go");WaitRow(100000);
            var pageSizeMenu=Walk(Find(root.RootElement,"result-page-size")).First(e=>e.Classes.Contains("aw-drop-down-button-trigger"));
            root.Input.Click(pageSizeMenu);Frame();
            Require(new[]{"page-size-100","page-size-200","page-size-500"}.All(id=>FindOrNull(root.RootElement,id) is null),"Result page sizes below 1000 are still present.");
            ClickFrame("page-size-2000");
            Require(Find(root.RootElement,"logical-page-number").TextContent.Contains("/ 50 页"),"Page size 2000 ineffective.");
            Set(root,"disk-jump","50");ClickFrame("disk-go");WaitLayout("第 50 / 50 页");
            WaitRow(98001);
            ClickFrame("select-batch-rows");Require(root.RootElement.TextContent.Contains("已选 2000 行"),"Logical page selection selected physical chunk.");
            ClickFrame("clear-selected-rows");
            ClickFrame("page-size-100000");
            Require(Find(root.RootElement,"logical-page-number").TextContent.Contains("第 1 / 1 页"),"100,000 rows must fit one logical page.");
            Set(root,"result-row-jump","1");ClickFrame("result-row-go");WaitRow(1);
            window.Resize(new Size(1280,1800),1);Frame();Frame();
            var tall=Find(root.RootElement,"result-grid");
            int visible=(int)Math.Floor((tall.GetBoundingClientRect().Height-28)/28);
            Require(visible>25,"Tall result viewport fixture too short: "+visible);
            Require(Mark(visible) is not null,"Same-width resize left blank rows in visible result viewport: "+visible);
            window.Resize(new Size(1280,800),1);Frame();Frame();
            var times=new List<double>();
            foreach(int row in new[]{1,50001,99976,207,65001,100000,101,90001,1,100000})
            {
                timer.Restart();Set(root,"result-row-jump",row.ToString());ClickFrame("result-row-go");
                WaitRow(row);times.Add(timer.Elapsed.TotalMilliseconds);
                Require(Walk(Find(root.RootElement,"result-grid")).Count(e=>e.Id?.StartsWith("result-row-",StringComparison.Ordinal)==true)<=25,"Page size materialized excess visual rows.");
            }
            var duration=Find(root.RootElement,"query-duration").TextContent;
            Require(duration.Contains("耗时")&&duration.Length>3,"Query elapsed missing.");
            var scroll=Find(root.RootElement,"result-grid").ScrollController??throw new Exception("No native result scrollbar.");
            Require(scroll.MaxOffset.Y>2_700_000&&scroll.MaxOffset.Y<2_800_040,"Virtual extent does not cover 100000 rows: "+scroll.MaxOffset.Y);
            var scrollTimer=Stopwatch.StartNew();
            scroll.JumpTo(0,195*28);Frame();WaitRow(196);WaitRow(201);
            Require(Mark(196) is not null&&Mark(201) is not null,"Visible rows did not bridge the physical chunk boundary.");
            double crossMs=scrollTimer.Elapsed.TotalMilliseconds;
            var secondRow=Mark(201)?.Parent??throw new Exception("Second chunk row missing.");
            root.Input.Click(secondRow.Children[3]);Frame();
            Require(root.RootElement.TextContent.Contains("第 201 行 · value：201"),"Cross-chunk cell selection resolved wrong value.");
            // A synthetic mouse wheel event enters through the exact runtime
            // pointer dispatch path, rather than invoking page buttons.
            var viewport=Find(root.RootElement,"result-grid");var bounds=viewport.GetBoundingClientRect();
            var header=Find(root.RootElement,"result-grid-header").GetBoundingClientRect();
            Require(header.Y>=bounds.Y-2&&header.Y<=bounds.Y+35,"Column header did not remain visible during virtual scroll.");
            double beforeWheel=scroll.OffsetY;
            var wheel=new RawPointerEvent(RawPointerEventType.Wheel,PointerType.Mouse,1,new Point(bounds.X+20,bounds.Y+Math.Min(60,bounds.Height/2)),PointerButtons.None,PointerButtons.None,KeyModifiers.None,TimeSpan.Zero,0,0,84,true);
            root.Input.DispatchPointer(wheel,viewport);Frame();
            for(int tries=0;tries<120&&Math.Abs(scroll.OffsetY-beforeWheel)<1;tries++){Frame();Thread.Sleep(2);}
            Require(Math.Abs(scroll.OffsetY-beforeWheel)>1,"Mouse wheel did not move virtual scrollbar.");
            WaitRow(1+(long)Math.Floor(scroll.OffsetY/28));
            Require(root.RootElement.TextContent.Contains("第 201 行 · value：201"),"Scrolling discarded selected cell identity.");
            // Sequential thumb changes while cache I/O is pending must finish at the latest offset.
            scroll.JumpTo(0,80000L*28);scroll.JumpTo(0,25000L*28);Frame();WaitRow(25001);
            // Returning to the displayed row before an off-screen disk read completes
            // is still the newest thumb position, not a request to show the stale read.
            scroll.JumpTo(0,80000L*28);host.RunFrame();
            scroll.JumpTo(0,25000L*28);host.RunFrame();
            do{timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(2);}
            while(Find(root.RootElement,"run-current").IsDisabled);
            Require(Math.Abs(scroll.OffsetY-25000L*28)<1&&Mark(25001) is not null,
                "Thumb returned to row 25001 but the renderer kept a superseded disk window.");
            scrollTimer.Restart();
            scroll.JumpTo(0,scroll.MaxOffset.Y);Frame();WaitRow(100000);
            double lastMs=scrollTimer.Elapsed.TotalMilliseconds;
            Require(Find(root.RootElement,"query-duration").TextContent==duration,"Query elapsed changed after scrolling.");
            Require(Walk(Find(root.RootElement,"result-grid")).Count(e=>e.Id?.StartsWith("result-row-",StringComparison.Ordinal)==true)<=25,"Virtual scroll over-realized rows.");
            Console.WriteLine($"VIRTUAL_SCROLL extent={scroll.MaxOffset.Y:F0}px cross_chunk_ms={crossMs:F1} scrollbar_end_ms={lastMs:F1} duration={duration}");
            ClickFrame("select-batch-rows");
            Require(root.RootElement.TextContent.Contains("本页超过 10000 行选择上限")&&root.RootElement.TextContent.Contains("已选 0 行"),"100k page selection exceeded safety bound.");
            Require(queries==1,"Paging re-executed the query.");
            // While a file picker holds a busy operation, user scrolling should
            // return to the old viewport without an after-layout feedback loop.
            ClickFrame("export-json");scroll.JumpTo(0,0);Frame();pendingExport.TrySetResult(null);WaitLayout("已取消导出。");
            Require(queries==1,"Cancelled export unexpectedly queried the server.");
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
