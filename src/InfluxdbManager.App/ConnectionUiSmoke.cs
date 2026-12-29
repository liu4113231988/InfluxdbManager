using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI.Threading;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

/// <summary>Exercises mounted AwAUI controls and real commands; no OS window or production database.</summary>
internal static partial class ConnectionUiSmoke
{
    public static void Verify()
    {
        var dir = Path.Combine(Path.GetTempPath(), "influx-ui-" + Guid.NewGuid().ToString("N"));
        var store = ConnectionStore.ForSmokeTests(Path.Combine(dir, "connections.json"));
        var originalDispatcher = Reactive.CurrentThreadDispatcher;
        var dispatcher = new TestDispatcher();
        var root = new UIRoot(dispatcher);
        try
        {
            root.Mount(new MainPage(store));
            root.RunUntilIdle();
            Click(root,"new");
            Set(root, "name", "中文连接");
            Set(root, "password", "test-secret");
            var password = (InputElement)Find(root.RootElement, "password");
            Require(password.IsPassword, "Password input isn't masked.");
            password.SelectAll();
            root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down,PhysicalKey.Backspace,KeyModifiers.None,false,0,TimeSpan.Zero,"Backspace"),"Backspace");
            root.RunUntilIdle();
            Require(((InputElement)Find(root.RootElement,"password")).Value.Length==0,"Password clearing failed.");
            Click(root, "save");
            var entry = store.Load().Items.Single();
            Require(entry.Profile.Name == "中文连接", "Save did not persist name.");
            Require(!File.ReadAllText(Path.Combine(dir, "connections.json")).Contains("test-secret"), "Secret persisted.");
            Click(root, "copy");
            Require(((InputElement)Find(root.RootElement, "password")).Value.Length == 0, "Copy retained password.");
            Click(root, "save");
            Require(store.Load().Items.Count == 2, "Copy did not create second connection.");
            Click(root, "up");
            Require(store.Load().Items[0].Profile.Name == "中文连接 副本", "Reorder did not persist.");
            Require(Find(root.RootElement,"delete").Classes.Contains("danger-action"),"Destructive delete button lost its danger styling.");
            Click(root, "delete");
            Require(store.Load().Items.Count == 2&&FindOrNull(root.RootElement,"delete-connection-dialog") is not null,"Delete lacked modal confirmation.");
            Click(root,"delete-local-confirm");
            Require(store.Load().Items.Count == 1, "Delete did not persist.");
            Click(root, "profile-" + entry.Id.ToString("N"));
            Click(root,"manager-edit");
            Require(((InputElement)Find(root.RootElement, "name")).Value == "中文连接", "Select did not load profile.");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var releaseSecondChunk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var server = ServeAsync(listener, releaseSecondChunk.Task, timeout.Token);
                Set(root, "password", "temporary-secret");
                Set(root, "address", $"http://127.0.0.1:{port}/api");
                Require(((InputElement)Find(root.RootElement, "password")).Value.Length == 0, "Address change retained credentials.");
                Set(root, "user", "first-user");
                Set(root, "password", "first-secret");
                Click(root, "allow-http-auth");
                Click(root, "test");
                while (!root.RootElement.TextContent.Contains("成功获取 1 个数据库", StringComparison.Ordinal))
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    dispatcher.Drain();
                    root.RunUntilIdle();
                    Thread.Sleep(5);
                }
                Require(root.RootElement.TextContent.Contains("testdb"), "Database preview missing.");
                Click(root, "open-query");
                Click(root, "db-testdb");
                WaitFor(root, dispatcher, timeout.Token, "测量列表：1 项");
                Set(root, "tree-filter", "no-match");
                Require(FindOrNull(root.RootElement, "measurement-fixture") is null, "Metadata filter did not hide non-match.");
                Set(root, "tree-filter", "fixture");
                Click(root, "measurement-fixture");
                Click(root, "preview-query");
                WaitFor(root, dispatcher, timeout.Token, "读取完成：30 行 / 7 列");
                Require(Find(root.RootElement, "result-0-1").TextContent.Contains("9223372036854775807"), "Query lost Int64.");
                Set(root,"result-row-jump","26");Click(root,"result-row-go");
                Require(Find(root.RootElement, "result-25-6").TextContent.Contains("last25"), "Grid paging lost values.");
                Click(root, "result-25-6");
                Require(root.RootElement.TextContent.Contains("第 26 行"), "Cell selection missing.");
                ObjectClick(root,"db-testdb","Retention");
                WaitFor(root, dispatcher, timeout.Token, "保留策略：1 项");
                Require(Find(root.RootElement,"metadata-grid").TextContent.Contains("autogen"),"Retention policy result missing.");
                ObjectClick(root,"measurement-fixture","FieldKeys");
                WaitFor(root, dispatcher, timeout.Token, "字段：1 项");
                Require(Find(root.RootElement,"metadata-grid").TextContent.Contains("value")&&Find(root.RootElement,"metadata-grid").TextContent.Contains("integer"),"Field result missing.");
                ObjectClick(root,"measurement-fixture","Series");
                WaitFor(root, dispatcher, timeout.Token, "序列：1 项");
                Require(root.RootElement.TextContent.Contains("fixture,site=alpha"), "Series tree missing.");
                ObjectClick(root,"measurement-fixture","TagKeys");
                WaitFor(root, dispatcher, timeout.Token, "标签键：1 项");
                ObjectClick(root,"measurement-fixture","TagValues");
                WaitFor(root,dispatcher,timeout.Token,"标签键：1 项");
                Click(root,"tag-site");
                WaitFor(root, dispatcher, timeout.Token, "标签值：1 项");
                Require(root.RootElement.TextContent.Contains("alpha"), "Tag values tree missing.");
                Click(root,"metadata-back");
                Require(Find(root.RootElement,"result-25-6").TextContent.Contains("last25"),"Metadata view replaced the query result.");
                var firstSession = SessionIds(root).Single();
                Click(root, "back");
                Click(root, "manager-new");
                Set(root, "name", "第二连接");
                using var secondListener = new TcpListener(IPAddress.Loopback, 0);
                secondListener.Start();
                try
                {
                    int secondPort = ((IPEndPoint)secondListener.LocalEndpoint).Port;
                    var secondServer = ServeSecondAsync(secondListener, timeout.Token);
                    Set(root, "address", $"http://127.0.0.1:{secondPort}/second");
                    Set(root, "database", "second_db");
                    Set(root, "user", "second-user");
                    Set(root, "password", "second-secret");
                    Click(root, "allow-http-auth");
                    Click(root, "open-query");
                    WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
                    var secondSession = SessionIds(root).Single(x => x != firstSession);
                    Require(SessionIds(root).Length == 2, "Two independent sessions were not opened.");
                    Set(root, "query-measurement", "other");
                    Click(root, "preview-query");
                    WaitFor(root, dispatcher, timeout.Token, "读取完成：1 行 / 2 列");
                    Require(Find(root.RootElement, "result-0-1").TextContent.Contains("second-only"), "Second result mismatch.");
                    secondServer.GetAwaiter().GetResult();
                    // Switch while a request against the second listener is pending; first session result is restored.
                    Click(root, "preview-query");
                    Click(root, firstSession);
                    Require(Find(root.RootElement, "result-25-6").TextContent.Contains("last25"), "First result / paging was not restored.");
                    Require(!root.RootElement.TextContent.Contains("second-only"),"Session metadata leaked.");
                    ObjectClick(root,"measurement-fixture","TagValues");
                    WaitFor(root,dispatcher,timeout.Token,"标签值：1 项");
                    Require(Find(root.RootElement,"metadata-grid").TextContent.Contains("alpha"),"Tag metadata not restored by re-opening.");
                    Click(root,"metadata-refresh");
                    WaitFor(root, dispatcher, timeout.Token, "标签值：1 项");
                    Require(Find(root.RootElement,"metadata-grid").TextContent.Contains("alpha"),"Tag values refresh missing.");
                    Click(root,"metadata-back");
                    Require(Find(root.RootElement, "result-25-6").TextContent.Contains("last25"),
                        "First session reused wrong connection or lost result.");
                    ObjectClick(root,secondSession,"Disconnect");
                    Require(SessionIds(root).SequenceEqual(new[]{firstSession}), "Close affected other sessions.");
                    Require(Find(root.RootElement, "result-25-6").TextContent.Contains("last25"), "Right-click disconnect of inactive session destroyed active result.");
                    Click(root, "generate-sql");
                    Require(((InputElement)Find(root.RootElement, "sql-editor")).Value.StartsWith("SELECT * FROM"), "Generated SQL missing.");
                    Set(root, "sql-editor", "DROP DATABASE testdb");
                    Click(root, "run-sql");
                    Require(root.RootElement.TextContent.Contains("只读校验未通过"), "Unsafe SQL reached connection.");
                    Set(root, "sql-editor", "SELECT value\nFROM fixture GROUP BY site");
                    Click(root, "preview-stream-all");
                    WaitFor(root, dispatcher, timeout.Token, "正在读取：已收到 1 批 / 1 行");
                    Require(Find(root.RootElement, "result-0-1").TextContent.Contains("stream-alpha"), "First chunk was not shown before EOF.");
                    releaseSecondChunk.TrySetResult();
                    WaitFor(root, dispatcher, timeout.Token, "流式查询完成：2 批 / 2 行");
                    Click(root, "result-set-next");
                    Require(Find(root.RootElement, "result-0-1").TextContent.Contains("stream-beta"), "Second series not selectable.");
                    Require(Find(root.RootElement, "result-set-label").TextContent.Contains("site=beta"), "Tag context missing.");
                    Click(root, "back");
                    Click(root, "manager-close");
                    Require(Find(root.RootElement, "result-0-1").TextContent.Contains("stream-beta") &&
                        ((InputElement)Find(root.RootElement,"sql-editor")).Value.Contains("GROUP BY site"), "Stream selection or SQL lost on session switch.");
                    Click(root, "preview-stream-all");
                    WaitFor(root, dispatcher, timeout.Token, "达到预览上限：保留 16 批 / 16 行");
                    Require(root.RootElement.TextContent.Contains("16 行")&&FindOrNull(root.RootElement,"stream-page-0") is null, "Preview exceeded cap or rendered physical chunk tabs.");

                    Click(root, "close-session");
                    Require(SessionIds(root).Length == 0, "Session close failed.");
                }
                finally { secondListener.Stop(); }
                server.GetAwaiter().GetResult();
                Click(root,"new");
                Set(root,"name","pending test");
                Set(root,"address",$"http://127.0.0.1:{port}/api");
                Set(root, "database", "scope");
                Require(!root.RootElement.TextContent.Contains("testdb"), "Stale database preview retained.");
                Set(root, "database", "scope");
                // A second test starts against a listening socket that never sends a response.
                // Switching profiles must immediately cancel and clear the old result.
                Click(root, "test");
                Click(root, "editor-cancel");
                Click(root, "manager-new");
                for (int spin = 0; spin < 15; spin++)
                {
                    dispatcher.Drain();
                    root.RunUntilIdle();
                    Thread.Sleep(5);
                }
                Require(root.RootElement.TextContent.Contains("填写连接信息后保存或测试") &&
                    !root.RootElement.TextContent.Contains("testdb"), "Late request changed the new draft.");
            }
            finally { timeout.Cancel(); listener.Stop(); }

            root.Unmount();
            root.Mount(new MainPage(store));
            root.RunUntilIdle();
            Require(Find(root.RootElement,"status-indicator").Classes.Contains("status-ok")&&
                Find(root.RootElement,"status-message").TextContent=="就绪","Initial status bar lacks the ready tone.");
            Require(root.RootElement.TextContent.Contains("没有打开的查询工作台")&&root.RootElement.TextContent.Contains("支持 InfluxDB 1.x"),
                "Empty workspace guidance missing.");
            Click(root,"back");
            Require(root.RootElement.TextContent.Contains("中文连接"), "Restart did not reload profile.");
            Click(root, "profile-" + entry.Id.ToString("N"));
            Click(root, "open-query");
            Click(root, "back");
            Require(SessionIds(root).Length == 1, "Back closed the session.");
            Click(root,"manager-edit");
            Set(root, "address", "http://localhost:9999");
            Click(root, "save");
            Require(SessionIds(root).Length == 0, "Editing saved endpoint retained stale connection session.");
            for (int i = 0; i < 8; i++)
            {
                Click(root, "open-query");
                Click(root, "back");
            }
            Click(root, "open-query");
            Require(SessionIds(root).Length == 8 && root.RootElement.TextContent.Contains("最多同时打开 8 个"),
                "Session cap not enforced.");
            Require(Find(root.RootElement,"status-indicator").Classes.Contains("status-error")&&
                Find(root.RootElement,"status-message").Classes.Contains("status-error"),"Blocked action did not mark the status bar as an error.");
            Click(root, "delete");
            Require(Find(root.RootElement,"status-indicator").Classes.Contains("status-ok")&&
                Find(root.RootElement,"status-message").Classes.All(c=>c!="status-error"),"A later neutral status kept the stale error tone.");
            Click(root,"delete-local-confirm");
            Require(store.Load().Items.Count == 0 && SessionIds(root).Length == 0, "Deleting saved connection retained sessions.");

        }
        finally
        {
            root.Unmount();
            Reactive.CurrentThreadDispatcher = originalDispatcher;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    internal static void VerifyDiskExport()
    {
        var dir = Path.Combine(Path.GetTempPath(), "influxui-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string cacheDir = Path.Combine(dir, "cache");
        var store = ConnectionStore.ForSmokeTests(Path.Combine(dir, "connections.json"));
        var original = Reactive.CurrentThreadDispatcher;
        var dispatcher = new TestDispatcher();
        var root = new UIRoot(dispatcher);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = ServeDiskExportAsync(listener, release.Task, timeout.Token);
        try
        {
            root.Mount(new MainPage(store, () => new QueryResultSpool(cacheDir),
                (format, _) => Task.FromResult<string?>(Path.Combine(dir, format == QueryExportFormat.Json ? "export.json" : "export.csv"))));
            root.RunUntilIdle();
            Click(root,"new");
            Set(root, "name", "disk fixture");
            Set(root, "address", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/disk");
            Set(root, "database", "fixture");
            Click(root, "open-query");
            WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Set(root, "sql-editor", "SELECT * FROM m");
            Click(root, "run-disk");
            WaitFor(root, dispatcher, timeout.Token, "查询完成：1 个结果集 / 20 行");
            Set(root, "result-row-jump", "20");
            Click(root, "result-row-go");
            WaitFor(root, dispatcher, timeout.Token, "结果集 1 / 1 · 20 行 · 第 1 / 1 页");
            Require(Find(root.RootElement, "result-0-0").TextContent.Contains("cache19"), "Last disk page missing.");
            var active = SessionIds(root).Single();
            var duration=Find(root.RootElement,"query-duration").TextContent;
            Require(duration.Contains("耗时"),"Query elapsed not displayed.");
            Click(root, "back");
            Click(root,"manager-close");
            Require(Find(root.RootElement, "result-0-0").TextContent.Contains("cache19"), "Disk result lost on switch.");
            Require(Find(root.RootElement,"query-duration").TextContent==duration,"Query elapsed not retained across connection dialog.");
            Click(root, "export-json");
            WaitFor(root, dispatcher, timeout.Token, "导出完成：20 批 / 20 行");
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "export.json"))))
                Require(doc.RootElement.GetProperty("chunks")[19].GetProperty("rows")[0][0].GetString() == "cache19",
                    "Export omitted pages or reran cached query.");
            Click(root, "run-disk");
            WaitFor(root, dispatcher, timeout.Token, "缓存中：已读取 1 行");
            Click(root, "cancel-sql");
            release.TrySetResult();
            Require(Find(root.RootElement, "result-0-0").TextContent.Contains("cache19"), "Cancelled disk read lost old result.");
            // Editing the query invalidates the sealed cache. Direct CSV intentionally reruns this new SQL.
            Set(root, "sql-editor", "SELECT value FROM m");
            Require(FindOrNull(root.RootElement, "disk-jump") is null, "Changed SQL retained stale disk cache.");
            Click(root, "export-csv");
            WaitFor(root, dispatcher, timeout.Token, "导出完成：20 批 / 20 行");
            Require(File.ReadAllText(Path.Combine(dir, "export.csv")).Contains("direct19"), "Direct stream export incomplete.");
            server.GetAwaiter().GetResult();
            Click(root, "close-session");
        }
        finally
        {
            release.TrySetResult();
            timeout.Cancel();
            listener.Stop();
            root.Unmount();
            Reactive.CurrentThreadDispatcher = original;
            // Cancelled background cleanup is asynchronous; bounded wait rather than deleting open files.
            for (int i = 0; Directory.Exists(cacheDir) && Directory.EnumerateFiles(cacheDir).Any() && i < 100; i++)
            { dispatcher.Drain(); Thread.Sleep(10); }
            Require(!Directory.Exists(cacheDir) || !Directory.EnumerateFiles(cacheDir).Any(), "Session cache files leaked.");
            Directory.Delete(dir, true);
        }
    }

    private static async Task ServeDiskExportAsync(TcpListener listener, Task release, CancellationToken token)
    {
        for (int q = -1; q < 3; q++)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var first = Uri.UnescapeDataString(await reader.ReadLineAsync(token) ?? "");
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(token))) { }
            if(q<0)
            {
                Require(first.StartsWith("GET /disk/query?db=fixture&q=SHOW MEASUREMENTS LIMIT 200"),"Wrong initial measurement request.");
                const string metadata="""{"results":[{"series":[{"columns":["name"],"values":[["m"]]}]}]}""";
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(metadata)}\r\nConnection: close\r\n\r\n{metadata}"),token);
                continue;
            }
            Require(first.StartsWith("GET /disk/query?db=fixture&chunked=true&chunk_size=200&q=SELECT ", StringComparison.Ordinal),
                "Wrong disk/export request.");
            string Chunk(string name) => "{\"results\":[{\"series\":[{\"name\":\"m\",\"columns\":[\"value\"],\"values\":[[\"" + name + "\"]]}]}]}\n";
            if (q == 1)
            {
                // A partial response held open until the UI cancels; no complete cache can replace the old one.
                string body = Chunk("incomplete");
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body) + 8192}\r\nConnection: close\r\n\r\n{body}"), token);
                await stream.FlushAsync(token);
                await release.WaitAsync(token);
                continue;
            }
            string response = string.Concat(Enumerable.Range(0, 20).Select(i => Chunk((q == 0 ? "cache" : "direct") + i)));
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response)}\r\nConnection: close\r\n\r\n{response}"), token);
        }
    }

    private static void WaitFor(UIRoot root, TestDispatcher dispatcher, CancellationToken token, string text)
    {
        while (!root.RootElement.TextContent.Contains(text, StringComparison.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            dispatcher.Drain();
            root.RunUntilIdle();
            Thread.Sleep(5);
        }
    }

    private static void Set(UIRoot root, string id, string text)
    {
        if(id=="address"&&FindOrNull(root.RootElement,id) is null&&FindOrNull(root.RootElement,"address-mode") is not null)
            Click(root,"address-mode");
        var input = (InputElement)Find(root.RootElement, id);
        Require(input.Focus(), "Input could not receive focus: " + id);
        input.SelectAll();
        if(text.Length==0)root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down,PhysicalKey.Backspace,KeyModifiers.None,false,0,TimeSpan.Zero,"Backspace"),"Backspace");
        else root.Input.DispatchTextInput(text);
        root.RunUntilIdle();
        Require(((InputElement)Find(root.RootElement, id)).Value == text, "Text input failed: " + id);
    }

    private static void Click(UIRoot root, string id)
    {
        if (FindOrNull(root.RootElement,id) is null)
        {
            string? menu = id switch
            {
                "configuration-import" or "configuration-export" => "menu-file",
                "configuration-settings" => "menu-tools",
                "menu-about" => "menu-help",
                "metadata-export-page" or "metadata-export-all" or "metadata-export-json" => "metadata-export-menu",
                "menu-search-measurements" or "menu-manage-series" or "menu-manage-cq" or "menu-manage-backfill" or "menu-manage-write" or "menu-create-database" or "menu-manage-server" or "menu-manage-retention" or "menu-running" or "menu-statistics" or "menu-diagnostics" => "menu-database",
                "run-disk" or "run-current-disk" or "preview-stream-all" or "preview-stream-current" or "cancel-sql" => "query-more-run",
                "export-json" or "export-csv" or "export-wide" => "result-export-menu",
                "editor-format" or "editor-comment" or "editor-undo" or "editor-redo" => "editor-actions",
                _ when id.StartsWith("page-size-") => "result-page-size",
                _ when id.StartsWith("tag-") => "metadata-tag-select",
                _ when id.StartsWith("time-mode-") => "time-menu",
                _ when id.StartsWith("copy-selected-") || id.StartsWith("export-selected-") => "selection-menu",
                _ => null
            };
            if (menu is not null)
            {
                var trigger = Walk(Find(root.RootElement,menu)).First(e=>e.Classes.Contains("aw-drop-down-button-trigger"));
                root.Input.Click(trigger);
                root.RunUntilIdle();
            }
        }
        root.Input.Click(Find(root.RootElement, id));
        root.RunUntilIdle();
    }

    private static void OpenObjectMenu(UIRoot root,string node)
    {
        var e=Find(root.RootElement,node);
        var b=e.GetBoundingClientRect();var at=new Point(b.X+b.Width/2,b.Y+b.Height/2);
        var down=new RawPointerEvent(RawPointerEventType.Down,PointerType.Mouse,1,at,PointerButtons.Right,PointerButtons.Right,KeyModifiers.None,TimeSpan.Zero,0,0,0,true);
        var up=new RawPointerEvent(RawPointerEventType.Up,PointerType.Mouse,1,at,PointerButtons.Right,PointerButtons.None,KeyModifiers.None,TimeSpan.Zero,0,0,0,true);
        root.Input.DispatchPointer(down,e);root.RunUntilIdle();
        root.Input.DispatchPointer(up,Find(root.RootElement,node));root.RunUntilIdle();
        Require(Walk(root.RootElement).Any(n=>n.ClassName=="aw-menu-content"),"Right-click did not open a native menu: "+node);
    }
    private static Element ObjectMenuItem(UIRoot root,string command)
    {
        var item=Find(root.RootElement,"object-action-"+command);
        while(item.Parent is{} parent&&!item.Classes.Contains("aw-menu-item"))item=parent;
        Require(item.Classes.Contains("aw-menu-item"),"Context header isn't a menu item.");
        return item;
    }
    private static void ObjectClick(UIRoot root,string node,string command)
    {
        OpenObjectMenu(root,node);
        var item=ObjectMenuItem(root,command);
        root.Input.Click(item);root.RunUntilIdle();
    }

    private static Element Find(Element start, string id)
    {
        if (start.Id == id) return start;
        foreach (var child in start.Children)
        {
            var match = FindOrNull(child, id);
            if (match is not null) return match;
        }
        throw new InvalidOperationException("Missing element: " + id);
    }

    private static Element? FindOrNull(Element start, string id)
    {
        if (start.Id == id) return start;
        foreach (var child in start.Children)
        {
            var match = FindOrNull(child, id);
            if (match is not null) return match;
        }
        return null;
    }

    private static string[] SessionIds(UIRoot root) => Walk(root.RootElement)
        .Select(e => e.Id).Where(id => id?.StartsWith("session-", StringComparison.Ordinal) == true)
        .Select(id => id!).ToArray();

    private static IEnumerable<Element> Walk(Element element)
    {
        yield return element;
        foreach (var child in element.Children)
            foreach (var next in Walk(child)) yield return next;
    }

    private static async Task ServeSecondAsync(TcpListener listener,CancellationToken token)
    {
        for(int i=0;i<2;i++)
        {
            using var connection=await listener.AcceptTcpClientAsync(token);
            await using var stream=connection.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            var request=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");
            await RequireAuthAsync(reader,token,"second-user:second-secret");
            Require(request.StartsWith(i==0?"GET /second/query?db=second_db&q=SHOW MEASUREMENTS LIMIT 200":"GET /second/query?db=second_db&q=SELECT * FROM \"other\"",StringComparison.Ordinal),
                "Second session targeted the wrong database or path.");
            string json=i==0?"""{"results":[{"series":[{"columns":["name"],"values":[["other"]]}]}]}""":
                """{"results":[{"series":[{"columns":["time","value"],"values":[["2026-01-01T00:00:00Z","second-only"]]}]}]}""";
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}"),token);
        }
    }

    private static async Task RequireAuthAsync(StreamReader reader, CancellationToken token, string value)
    {
        bool found = false;
        string expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        for (var line = await reader.ReadLineAsync(token); !string.IsNullOrEmpty(line); line = await reader.ReadLineAsync(token))
            if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                found = string.Equals(line["Authorization:".Length..].Trim(), expected, StringComparison.Ordinal);
        Require(found, "Wrong or missing session credentials.");
    }

    private static async Task ServeAsync(TcpListener listener, Task releaseSecondChunk, CancellationToken token)
    {
        for (int i = 0; i < 16; i++)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var first = await reader.ReadLineAsync(token);
            await RequireAuthAsync(reader, token, "first-user:first-secret");
            Require(first?.StartsWith(i == 0 ? "GET /api/ping " : "GET /api/query?", StringComparison.Ordinal) == true,
                "UI targeted wrong URL.");
            if (i >= 14)
            {
                string decoded = Uri.UnescapeDataString(first ?? "");
                Require(decoded.StartsWith("GET /api/query?db=testdb&chunked=true&chunk_size=200&q=SELECT value", StringComparison.Ordinal),
                    "Stream query routed to incorrect database/method.");
                const string alpha = """{"results":[{"series":[{"name":"fixture","tags":{"site":"alpha"},"columns":["time","value"],"values":[["t","stream-alpha"]],"partial":true}]}]}""";
                const string beta = """{"results":[{"series":[{"name":"fixture","tags":{"site":"beta"},"columns":["time","value"],"values":[["u","stream-beta"]]}]}]}""";
                if (i == 14)
                {
                    string firstBody = alpha + "\n";
                    int count = Encoding.UTF8.GetByteCount(firstBody + beta);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {count}\r\nConnection: close\r\n\r\n{firstBody}"), token);
                    await stream.FlushAsync(token);
                    await releaseSecondChunk.WaitAsync(token);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(beta), token);
                }
                else
                {
                    string body = string.Concat(Enumerable.Repeat(beta + "\n", 17));
                    await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}"), token);
                }
                continue;
            }
            if (i >= 2)
            {
                string decoded = Uri.UnescapeDataString(first ?? "");
                Require(decoded.StartsWith("GET /api/query?db=testdb&q=", StringComparison.Ordinal), "First connection database scope changed.");
                string expectedQuery = i switch { 2 => "SHOW MEASUREMENTS", 3 => "SELECT * FROM", 4 => "SHOW RETENTION POLICIES", 5 => "SHOW FIELD KEYS", 6 => "SHOW SERIES", 7 or 8 or 10 or 12 => "SHOW TAG KEYS", _ => "SHOW TAG VALUES" };
                Require(decoded.Contains("&q=" + expectedQuery, StringComparison.Ordinal), "Unexpected metadata request.");
            }
            string json = i switch
            {
                2 => """{"results":[{"series":[{"columns":["name"],"values":[["fixture"]]}]}]}""",
                3 => """{"results":[{"series":[{"columns":["time","value","nullable","c3","c4","c5","last"],"values":[""" +
                    string.Join(",", Enumerable.Range(0, 30).Select(n => $"[\"2026-01-01T00:00:00Z\",9223372036854775807,null,3,4,5,\"last{n}\"]")) +
                    "]}]}]}",
                4 => """{"results":[{"series":[{"columns":["name","duration","default"],"values":[["autogen","0s",true]]}]}]}""",
                5 => """{"results":[{"series":[{"columns":["fieldKey","fieldType"],"values":[["value","integer"]]}]}]}""",
                6 => """{"results":[{"series":[{"columns":["key"],"values":[["fixture,site=alpha"]]}]}]}""",
                7 or 8 or 10 or 12 => """{"results":[{"series":[{"columns":["tagKey"],"values":[["site"]]}]}]}""",
                9 or 11 or 13 => """{"results":[{"series":[{"columns":["key","value"],"values":[["site","alpha"]]}]}]}""",
                _ => """{"results":[{"series":[{"columns":["name"],"values":[["testdb"]]}]}]}"""
            };
            string response = i == 0
                ? "HTTP/1.1 204 No Content\r\nX-Influxdb-Version: 1.12.3\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), token);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Connection UI smoke: " + message);
    }

    private sealed class TestDispatcher : IDispatcher
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly ConcurrentQueue<Action> _queue = new();
        public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread;
        public void Post(Action action) => _queue.Enqueue(action);
        public void Drain()
        {
            while (_queue.TryDequeue(out var action)) action();
        }
    }
}
