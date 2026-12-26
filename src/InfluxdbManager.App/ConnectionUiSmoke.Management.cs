using System.Net;
using System.Net.Sockets;
using System.Text;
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
            Click(root,"manage-objects");
            Require(FindOrNull(root.RootElement,"db-a") is null,"Large database list rendered unbounded.");
            Set(root,"tree-filter","a");
            Click(root,"db-a");
            ObjectClick(root,"db-a","DropDatabase");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null&&FindOrNull(root.RootElement,"manage-confirm-name") is null&&
                root.RootElement.TextContent.Contains("DROP DATABASE \"a\""),"Delete lacked modal or showed wrong target.");
            Require(!received.Task.IsCompleted,"Opening deletion modal triggered mutation.");
            Click(root,"manage-cancel");
            Set(root,"tree-filter","b");
            Click(root,"db-b");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Database switch retained old confirmation.");
            Set(root,"tree-filter","a");
            Click(root,"db-a");
            Click(root,"manage-drop-db");
            Require(FindOrNull(root.RootElement,"delete-object-dialog") is not null,"Management delete didn't open confirmation dialog.");
            Click(root,"manage-cancel");
            Require(FindOrNull(root.RootElement,"manage-confirm") is null,"Cancel retained pending mutation.");
            Click(root,"manage-reload-rps");
            WaitFor(root,dispatcher,timeout.Token,"保留策略：1 项");
            Click(root,"manage-rp-0");
            Set(root,"manage-duration","60d");
            Click(root,"manage-alter-rp");
            Require(root.RootElement.TextContent.Contains("ALTER RETENTION POLICY \"rp\" ON \"a\" DURATION 60d"), "SQL confirmation wrong.");
            Set(root,"manage-confirm-name","rp");
            Click(root,"manage-confirm");
            received.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            Click(root,"new"); // Cannot change connection while a mutation is in flight.
            Require(FindOrNull(root.RootElement,"manage-db-name") is not null, "Mutation allowed session switch.");
            release.TrySetResult();
            WaitFor(root,dispatcher,timeout.Token,"服务器拒绝命令");
            Require(!root.RootElement.TextContent.Contains("服务器已确认命令成功"), "HTTP 200 statement error reported success.");
            // A database row is selected: server-wide creation must still be reachable.
            Require(!Find(root.RootElement,"toolbar-create").IsDisabled,"Create database disabled when a child database is selected.");
            Click(root,"toolbar-create");
            Require(FindOrNull(root.RootElement,"create-database-panel") is not null,"Create action did not open focused form.");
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
            server.GetAwaiter().GetResult();
            Require(FindOrNull(root.RootElement,"sql-editor") is not null,"Successful creation did not return to query workspace.");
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
        for (int i=0;i<5;i++)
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
            if (i is 0 or 4)
            {
                Require(first=="GET /admin-test/query?q=SHOW DATABASES HTTP/1.1","Wrong database list request.");
                response=i==0 ? "{\"results\":[{\"series\":[{\"columns\":[\"name\"],\"values\":[" + string.Join(",",Enumerable.Range(0,201).Select(n => "[\"dummy-"+n+"\"]")) + ",[\"a\"],[\"b\"]]}]}]}" :
                    """{"results":[{"series":[{"columns":["name"],"values":[["a"],["b"],["c"]]}]}]}""";
            }
            else if (i==1)
            {
                Require(first.StartsWith("GET /admin-test/query?db=a&q=SHOW RETENTION POLICIES ON \"a\""),"Wrong RP list.");
                response="""{"results":[{"series":[{"columns":["name","duration","shardGroupDuration","replicaN","default"],"values":[["rp","30d","1h",1,true]]}]}]}""";
            }
            else if (i==2)
            {
                Require(first=="POST /admin-test/query HTTP/1.1" && body=="q=ALTER RETENTION POLICY \"rp\" ON \"a\" DURATION 60d REPLICATION 1&db=a","Wrong ALTER POST.");
                received.TrySetResult(); await release.WaitAsync(token);
                response="""{"results":[{"error":"refused"}]}""";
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
