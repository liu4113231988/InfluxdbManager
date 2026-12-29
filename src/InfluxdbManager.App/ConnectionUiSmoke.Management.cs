using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal static partial class ConnectionUiSmoke
{
    internal static void VerifyManagement()
    {
        string dir = Path.Combine(Path.GetTempPath(), "influx-management-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var original = Reactive.CurrentThreadDispatcher;
        var dispatcher = new TestDispatcher();
        var root = new UIRoot(dispatcher);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = ServeManagementAsync(listener,received,release.Task,timeout.Token);
        try
        {
            root.Mount(new MainPage(ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"))));
            root.RunUntilIdle();
            Click(root,"new");Set(root,"name","management fixture");
            Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/admin-test");
            Click(root,"token-auth");
            Set(root,"password","fixture-token");
            Click(root,"allow-http-auth");
            Click(root,"save");
            Require(!File.ReadAllText(Path.Combine(dir,"connections.json")).Contains("fixture-token"), "Token persisted.");
            Click(root,"open-query");
            WaitFor(root,dispatcher,timeout.Token,"数据库列表：203 项");
            Require(FindOrNull(root.RootElement,"db-a") is null,"Large database list rendered unbounded.");
            Set(root,"tree-filter","a");
            Click(root,"db-a");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Set(root,"sql-editor","SELECT * FROM original_draft");
            Set(root,"tree-filter","b");
            ObjectClick(root,"db-b","NewQuery");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value==""&&((InputElement)Find(root.RootElement,"query-db")).Value=="b","Context new tab bound wrong database.");
            Click(root,"query-tab-1");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT * FROM original_draft"&&((InputElement)Find(root.RootElement,"query-db")).Value=="a","New tab damaged source document's target or SQL.");
            Click(root,"query-tab-close-2");Set(root,"tree-filter","a");
            Click(root,"query-tab-add");
            Require(((InputElement)Find(root.RootElement,"query-db")).Value=="a","New tab didn't bind active database.");
            Set(root,"tree-filter","a");
            ObjectClick(root,"db-a","DropDatabase");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null&&FindOrNull(root.RootElement,"manage-confirm-name") is null&&
                root.RootElement.TextContent.Contains("DROP DATABASE \"a\""),"Delete lacked modal or showed wrong target.");
            Require(!received.Task.IsCompleted,"Opening deletion modal triggered mutation.");
            Click(root,"manage-cancel");
            Set(root,"tree-filter","b");
            Click(root,"db-b");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Database switch retained old confirmation.");
            Set(root,"tree-filter","a");
            Click(root,"db-a");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Click(root,"open-objects-menu");
            Click(root,"manage-drop-db");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null,"Management delete didn't open confirmation dialog.");
            Click(root,"manage-cancel");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Cancel retained pending mutation.");
            Click(root,"back-to-query");Click(root,"menu-manage-retention");
            WaitFor(root,dispatcher,timeout.Token,"保留策略：1 项");
            Require(FindOrNull(root.RootElement,"retention-management-panel") is not null&&FindOrNull(root.RootElement,"manage-db-name") is null&&FindOrNull(root.RootElement,"manage-drop-measurement") is null,"Retention dialog has unrelated forms.");
            Click(root,"manage-rp-0");
            Click(root,"manage-drop-rp");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null&&root.RootElement.TextContent.Contains("默认保留策略"),
                "Dropping the default retention policy lacked a specific risk warning.");
            Click(root,"manage-cancel");
            Set(root,"manage-duration","60d");
            Click(root,"manage-alter-rp");
            Require(root.RootElement.TextContent.Contains("ALTER RETENTION POLICY \"rp\" ON \"a\" DURATION 60d"), "SQL confirmation wrong.");
            Set(root,"manage-confirm-name","rp");
            Click(root,"manage-confirm");
            received.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            Require(Find(root.RootElement,"back-to-query").IsDisabled,"Management dialog can close while mutation runs.");
            root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down,PhysicalKey.Escape,KeyModifiers.None,false,0,TimeSpan.Zero,"Escape"),"Escape");
            root.RunUntilIdle();
            Require(FindOrNull(root.RootElement,"management-dialog-body") is not null,"Escape closed an in-flight mutation dialog.");
            Click(root,"new"); // Cannot change connection while a mutation is in flight.
            Require(FindOrNull(root.RootElement,"manage-confirm") is not null || FindOrNull(root.RootElement,"retention-management-panel") is not null, "Mutation allowed session switch.");
            release.TrySetResult();
            WaitFor(root,dispatcher,timeout.Token,"服务器拒绝命令");
            Require(!root.RootElement.TextContent.Contains("服务器已确认命令成功"), "HTTP 200 statement error reported success.");
            Click(root,"back-to-query");
            Click(root,"query-tab-1");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT * FROM original_draft"&&FindOrNull(root.RootElement,"measurement-m") is null&&root.RootElement.TextContent.Contains("对象或数据已变更"),"Inactive tab's SQL/metadata invalidation incorrect.");
            Click(root,"query-tab-3");
            // A database row is selected: server-wide creation must still be reachable.
            Require(!Find(root.RootElement,"toolbar-create").IsDisabled,"Create database disabled when a child database is selected.");
            Click(root,"toolbar-create");
            Require(FindOrNull(root.RootElement,"create-database-panel") is not null,"Create action did not open focused form.");
            Set(root,"manage-db-name","a");
            Require(Find(root.RootElement,"manage-create-db").IsDisabled&&root.RootElement.TextContent.Contains("已存在"),
                "Duplicate database creation was allowed.");
            Set(root,"manage-db-name","cancelled");
            Click(root,"manage-create-db");Click(root,"manage-cancel");
            Require(FindOrNull(root.RootElement,"create-database-panel") is not null,"Cancel did not return to focused create form.");
            Click(root,"back-to-query");
            Click(root,"menu-create-database");
            Require(FindOrNull(root.RootElement,"create-database-panel") is not null,"Database menu did not open focused form.");
            Set(root,"manage-db-name","c");
            Click(root,"manage-create-db");
            Click(root,"manage-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器已确认命令成功");
            Set(root,"tree-filter","c");
            Require(FindOrNull(root.RootElement,"db-c") is not null, "Created database was not refreshed.");
            Require(FindOrNull(root.RootElement,"sql-editor") is not null,"Successful creation did not return to query workspace.");
            // Successful delete followed by a failed catalog request must not
            // wipe out the remaining databases or retain the deleted target.
            ObjectClick(root,"db-c","DropDatabase");Click(root,"manage-confirm");
            WaitFor(root,dispatcher,timeout.Token,"元数据刷新失败");
            Require(FindOrNull(root.RootElement,"db-c") is null,"Acknowledged deleted DB remains in tree.");
            Set(root,"tree-filter","a");
            Require(FindOrNull(root.RootElement,"db-a") is not null,"Failed refresh erased an unrelated database.");
            Set(root,"tree-filter","b");
            Require(FindOrNull(root.RootElement,"db-b") is not null,"Failed refresh erased another database.");
            server.GetAwaiter().GetResult();
            Click(root,"close-session");
        }
        finally
        {
            release.TrySetResult(); timeout.Cancel(); listener.Stop();
            root.Unmount(); Reactive.CurrentThreadDispatcher = original;
            Directory.Delete(dir,true);
        }
    }

    private static async Task ServeManagementAsync(TcpListener listener, TaskCompletionSource received, Task release, CancellationToken token)
    {
        for (int i=0;i<12;i++)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first = Uri.UnescapeDataString(await reader.ReadLineAsync(token) ?? "");
            int length=0; bool auth=false;
            for (var line=await reader.ReadLineAsync(token); !string.IsNullOrEmpty(line); line=await reader.ReadLineAsync(token))
            {
                if (line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)) length=int.Parse(line.Split(':')[1]);
                if (line.Equals("Authorization: Bearer fixture-token",StringComparison.Ordinal)) auth=true;
            }
            Require(auth,"Wrong management token.");
            string body="";
            if (length>0)
            {
                var chars=new char[length];
                int at=0; while(at<length) { int n=await reader.ReadAsync(chars.AsMemory(at),token); if(n==0) throw new EndOfStreamException(); at+=n; }
                body=Uri.UnescapeDataString(new string(chars).Replace("+"," "));
            }
            string response;
            if (i is 0 or 6 or 8 or 9)
            {
                Require(first=="GET /admin-test/query?q=SHOW DATABASES HTTP/1.1","Wrong database list request.");
                response=i==0 ? "{\"results\":[{\"series\":[{\"columns\":[\"name\"],\"values\":[" + string.Join(",",Enumerable.Range(0,201).Select(n => "[\"dummy-"+n+"\"]")) + ",[\"a\"],[\"b\"]]}]}]}" : i==6?"""{"results":[{"series":[{"columns":["name"],"values":[["a"],["b"]]}]}]}""":
                    """{"results":[{"series":[{"columns":["name"],"values":[["a"],["b"],["c"]]}]}]}""";
            }
            else if (i is 1 or 2 or 3)
            {
                Require(first.Contains("q=SHOW MEASUREMENTS"),"Wrong measurement list request.");
                response="""{"results":[{"series":[{"columns":["name"],"values":[["m"]]}]}]}""";
            }
            else if (i==4)
            {
                Require(first.StartsWith("GET /admin-test/query?db=a&q=SHOW RETENTION POLICIES ON \"a\""),"Wrong RP list.");
                response="""{"results":[{"series":[{"columns":["name","duration","shardGroupDuration","replicaN","default"],"values":[["rp","30d","1h",1,true]]}]}]}""";
            }
            else if (i==5)
            {
                Require(first=="POST /admin-test/query HTTP/1.1" && body=="q=ALTER RETENTION POLICY \"rp\" ON \"a\" DURATION 60d REPLICATION 1&db=a","Wrong ALTER POST.");
                received.TrySetResult(); await release.WaitAsync(token);
                response="""{"results":[{"error":"refused"}]}""";
            }
            else if(i==10)
            {
                Require(first=="POST /admin-test/query HTTP/1.1" && body=="q=DROP DATABASE \"c\"","Wrong DROP POST.");
                response="""{"results":[{"statement_id":0}]}""";
            }
            else if(i==11)
            {
                Require(first=="GET /admin-test/query?q=SHOW DATABASES HTTP/1.1","Wrong refresh after DROP.");
                response="""{"results":[{"error":"fixture catalog unavailable"}]}""";
            }
            else
            {
                Require(first=="POST /admin-test/query HTTP/1.1" && body=="q=CREATE DATABASE \"c\"","Wrong CREATE POST.");
                response="""{"results":[{"statement_id":0}]}""";
            }
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response)}\r\nConnection: close\r\n\r\n{response}"),token);
        }
    }
}
