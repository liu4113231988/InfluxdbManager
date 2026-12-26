using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

/// <summary>Exercises mounted AwAUI controls and real commands; no OS window or production database.</summary>
internal static class ConnectionUiSmoke
{
    public static void Verify()
    {
        var dir = Path.Combine(Path.GetTempPath(), "influx-ui-" + Guid.NewGuid().ToString("N"));
        var store = new ConnectionStore(Path.Combine(dir, "connections.json"));
        var originalDispatcher = Reactive.CurrentThreadDispatcher;
        var dispatcher = new TestDispatcher();
        var root = new UIRoot(dispatcher);
        try
        {
            root.Mount(new MainPage(store));
            root.RunUntilIdle();
            Set(root, "name", "中文连接");
            Set(root, "password", "test-secret");
            var password = (InputElement)Find(root.RootElement, "password");
            Require(password.IsPassword, "Password input isn't masked.");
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
            Click(root, "delete");
            Require(store.Load().Items.Count == 2, "Delete lacked confirmation.");
            Click(root, "delete");
            Require(store.Load().Items.Count == 1, "Delete did not persist.");
            Click(root, "profile-" + entry.Id.ToString("N"));
            Require(((InputElement)Find(root.RootElement, "name")).Value == "中文连接", "Select did not load profile.");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var server = ServeAsync(listener, timeout.Token);
                Set(root, "password", "temporary-secret");
                Set(root, "address", $"http://127.0.0.1:{port}/api");
                Require(((InputElement)Find(root.RootElement, "password")).Value.Length == 0, "Address change retained credentials.");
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
                Set(root, "query-db", "testdb");
                Click(root, "load-measurements");
                WaitFor(root, dispatcher, timeout.Token, "测点列表：1 项");
                Click(root, "measurement-fixture");
                Click(root, "preview-query");
                WaitFor(root, dispatcher, timeout.Token, "读取完成：30 行 / 7 列");
                Require(Find(root.RootElement, "result-0-1").TextContent.Contains("9223372036854775807"), "Query lost Int64.");
                Click(root, "next-rows");
                Click(root, "next-cols");
                Require(Find(root.RootElement, "result-25-6").TextContent.Contains("last25"), "Grid paging lost values.");
                Click(root, "result-25-6");
                Require(root.RootElement.TextContent.Contains("第 26 行"), "Cell selection missing.");
                Click(root, "back");
                server.GetAwaiter().GetResult();
                Set(root, "database", "scope");
                Require(!root.RootElement.TextContent.Contains("testdb"), "Stale database preview retained.");
                Set(root, "database", "scope");
                // A second test starts against a listening socket that never sends a response.
                // Switching profiles must immediately cancel and clear the old result.
                Click(root, "test");
                Click(root, "new");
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
            Require(root.RootElement.TextContent.Contains("中文连接"), "Restart did not reload profile.");
        }
        finally
        {
            root.Unmount();
            Reactive.CurrentThreadDispatcher = originalDispatcher;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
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
        var input = (InputElement)Find(root.RootElement, id);
        Require(input.Focus(), "Input could not receive focus: " + id);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        root.RunUntilIdle();
        Require(((InputElement)Find(root.RootElement, id)).Value == text, "Text input failed: " + id);
    }

    private static void Click(UIRoot root, string id)
    {
        root.Input.Click(Find(root.RootElement, id));
        root.RunUntilIdle();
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

    private static async Task ServeAsync(TcpListener listener, CancellationToken token)
    {
        for (int i = 0; i < 4; i++)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var first = await reader.ReadLineAsync(token);
            for (var line = await reader.ReadLineAsync(token); !string.IsNullOrEmpty(line); line = await reader.ReadLineAsync(token)) { }
            Require(first?.StartsWith(i == 0 ? "GET /api/ping " : "GET /api/query?", StringComparison.Ordinal) == true,
                "UI targeted wrong URL.");
            string json = i switch
            {
                2 => """{"results":[{"series":[{"columns":["name"],"values":[["fixture"]]}]}]}""",
                3 => """{"results":[{"series":[{"columns":["time","value","nullable","c3","c4","c5","last"],"values":[""" +
                    string.Join(",", Enumerable.Range(0, 30).Select(n => $"[\"2026-01-01T00:00:00Z\",9223372036854775807,null,3,4,5,\"last{n}\"]")) +
                    "]}]}]}",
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
