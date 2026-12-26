using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal static partial class ConnectionUiSmoke
{
    internal static void VerifyConnectionDialogs()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-connection-ui-"+Guid.NewGuid().ToString("N"));
        var store=ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"));
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var server=ServeConnectionPingAsync(listener,timeout.Token);
        try
        {
            root.Mount(new MainPage(store));root.RunUntilIdle();
            Require(FindOrNull(root.RootElement,"connection-edit-dialog") is null,"Connection form occupies the main workspace.");
            Click(root,"back");Require(FindOrNull(root.RootElement,"saved-connections-table") is not null,"Manager dialog absent.");
            Click(root,"manager-new");Set(root,"name","host fixture");
            Set(root,"host","::1");Set(root,"port","70000");Click(root,"save");
            Require(store.Load().Items.Count==0&&FindOrNull(root.RootElement,"connection-edit-dialog") is not null,"Invalid port saved or closed editor.");
            Set(root,"port","8443");Click(root,"use-ssl");Click(root,"save");
            var saved=store.Load().Items.Single();
            Require(saved.Profile.Address=="https://[::1]:8443"&&FindOrNull(root.RootElement,"saved-connections-table") is not null,"IPv6/SSL endpoint incorrect or save didn't return to manager.");
            Click(root,"manager-edit");Require(((InputElement)Find(root.RootElement,"port")).Value=="8443","Port editor didn't reload.");
            Set(root,"name","unsaved");Set(root,"password","unsaved-secret");Click(root,"editor-cancel");
            Require(store.Load().Items.Single().Profile.Name=="host fixture","Cancel saved uncommitted changes.");
            Click(root,"manager-edit");Require(((InputElement)Find(root.RootElement,"password")).Value.Length==0,"Cancel retained a credential.");
            Set(root,"address","https://example.invalid:9443/proxy/influx");Click(root,"address-mode");
            Require(FindOrNull(root.RootElement,"address") is not null&&((InputElement)Find(root.RootElement,"address")).Value.EndsWith("/proxy/influx"),"Full URL toggle dropped reverse-proxy path.");
            Click(root,"save");
            Require(store.Load().Items.Single().Profile.Address=="https://example.invalid:9443/proxy/influx","Proxy URL changed while saving.");
            Click(root,"manager-new");Set(root,"name","Ping fixture");
            Set(root,"host","127.0.0.1");Set(root,"port",((IPEndPoint)listener.LocalEndpoint).Port.ToString());
            Set(root,"user","fixture-reader");Set(root,"password","fixture-secret");Click(root,"allow-http-auth");
            Click(root,"ping");WaitFor(root,dispatcher,timeout.Token,"服务可达，未验证数据库权限");
            Click(root,"test");WaitFor(root,dispatcher,timeout.Token,"成功获取 1 个数据库");
            Require(root.RootElement.TextContent.Contains("fixture-db"),"Test didn't display database metadata.");
            Click(root,"save");
            var protectedEntry=store.Load().Items.Single(x=>x.Profile.Name=="Ping fixture");
            Require(store.TryReadCredential(protectedEntry,out var decoded)&&decoded=="fixture-secret"&&protectedEntry.AllowHttpAuth,
                "Saved authentication did not roundtrip.");
            Click(root,"manager-edit");
            Require(((InputElement)Find(root.RootElement,"password")).Value=="fixture-secret"&&((InputElement)Find(root.RootElement,"password")).IsPassword,"Edit did not restore masked credential.");
            Set(root,"password","discard-me");Click(root,"editor-cancel");Click(root,"manager-edit");
            Require(((InputElement)Find(root.RootElement,"password")).Value=="fixture-secret","Cancel changed the stored credential.");
            Set(root,"password","updated-fixture-secret");Click(root,"save");
            var changed=store.Load().Items.Single(x=>x.Id==protectedEntry.Id);
            Require(changed.ProtectedCredential!=protectedEntry.ProtectedCredential&&store.TryReadCredential(changed,out var updated)&&updated=="updated-fixture-secret",
                "Editing and saving did not replace the protected password.");
            Click(root,"manager-close");
            Require(FindOrNull(root.RootElement,"connection-list-dialog") is null&&FindOrNull(root.RootElement,"connection-edit-dialog") is null,"Dialog didn't close.");
            Require(!File.ReadAllText(Path.Combine(dir,"connections.json")).Contains("fixture-secret"),"Connection settings persisted plaintext credential.");
            root.Unmount();
            root.Mount(new MainPage(OperatingSystem.IsWindows()?new ConnectionStore(Path.Combine(dir,"connections.json")):store));root.RunUntilIdle();
            Click(root,"back");Click(root,"profile-"+protectedEntry.Id.ToString("N"));Click(root,"open-query");
            WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Require(FindOrNull(root.RootElement,"connection-edit-dialog") is null,"Saved credential required re-entry after restart.");
            server.GetAwaiter().GetResult();
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException)when(timeout.IsCancellationRequested){}
            if(Directory.Exists(dir))Directory.Delete(dir,true);
        }
    }
    private static async Task ServeConnectionPingAsync(TcpListener listener,CancellationToken token)
    {
        string expected="Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture-reader:fixture-secret"));
        for(int i=0;i<4;i++)
        {
            using var client=await listener.AcceptTcpClientAsync(token);
            await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string path=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");
            string? auth=null;
            for(var line=await reader.ReadLineAsync(token);!string.IsNullOrEmpty(line);line=await reader.ReadLineAsync(token))
                if(line.StartsWith("Authorization:",StringComparison.OrdinalIgnoreCase))auth=line["Authorization:".Length..].Trim();
            Require(i==0?auth is null:i==3?auth=="Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture-reader:updated-fixture-secret")):auth==expected,"Ping sent credentials or Test omitted expected authorization.");
            Require(path.StartsWith(i<2?"GET /ping ":"GET /query?q=SHOW DATABASES ",StringComparison.Ordinal),"Ping/Test used wrong route.");
            string response=i<2?"HTTP/1.1 204 No Content\r\nX-Influxdb-Version: 1.12.3\r\nContent-Length: 0\r\nConnection: close\r\n\r\n":
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"results\":[{\"series\":[{\"columns\":[\"name\"],\"values\":[[\"fixture-db\"]]}]}]}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response),token);
        }
    }
}
