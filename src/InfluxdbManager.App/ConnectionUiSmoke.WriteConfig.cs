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
    internal static void VerifyWriteAndConfiguration()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-write-config-ui-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var store=ConnectionStore.ForSmokeTests(Path.Combine(dir,"config","connections.json"));
        var id=Guid.NewGuid();store.Save([new(id,new("seed","https://example.invalid","db","reader"))],"");
        string exported=Path.Combine(dir,"export.json"),imported=Path.Combine(dir,"import.json"),lp=Path.Combine(dir,"batch.lp");
        ConnectionArchive.ExportAsync(imported,[new(Guid.NewGuid(),new("seed","https://other.invalid",UseToken:true,MiniInflux:true))]).GetAwaiter().GetResult();
        string largeImport=Path.Combine(dir,"large.json"),selectedImport=imported;
        ConnectionArchive.ExportAsync(largeImport,Enumerable.Range(1,205).Select(i=>new SavedConnection(Guid.NewGuid(),new("browse-"+i,"https://example.invalid"))).ToArray()).GetAwaiter().GetResult();
        File.WriteAllText(lp,"batch value=1i\nbatch value=2i");
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var writes=new ConcurrentQueue<string>();var server=ServeWriteAsync(listener,writes,timeout.Token);
        try
        {
            root.Mount(new MainPage(store,localPicker:(kind,_)=>Task.FromResult<string?>(kind switch
            {LocalFileKind.ConnectionImport=>selectedImport,LocalFileKind.ConnectionExport=>exported,_=>lp})));root.RunUntilIdle();
            Click(root,"configuration-export");WaitFor(root,dispatcher,timeout.Token,"已导出 1 个新版连接");
            Require(ConnectionArchive.ReadAsync(exported).GetAwaiter().GetResult().Single().Name=="seed","Archive export missing.");
            selectedImport=largeImport;
            Click(root,"configuration-import");WaitFor(root,dispatcher,timeout.Token,"导入预览：新增 205");
            var importList=Find(root.RootElement,"configuration-import-lines");
            Require(importList.TextContent.Contains("browse-205")&&store.Load().Items.Count==1,"Import preview silently omitted final profiles or persisted early.");
            Click(root,"config-back");selectedImport=imported;
            Click(root,"configuration-import");WaitFor(root,dispatcher,timeout.Token,"导入预览：新增 1");
            Require(store.Load().Items.Count==1,"Import saved before confirmation.");
            Click(root,"config-import-confirm");Require(store.Load().Items.Count==2&&store.Load().Items[0].Id==id,"Merge replaced saved connection.");
            Click(root,"configuration-settings");Set(root,"settings-batch","1");Require(FindOrNull(root.RootElement,"settings-rows") is null,"Obsolete query row-window setting is still visible.");Click(root,"settings-theme-Dark");Click(root,"settings-save");
            Require(new SettingsStore(Path.Combine(store.ConfigurationDirectory,"settings.json")).Load().Settings==new ManagerSettings(UiTheme.Dark,WriteBatchPoints:1),"Settings UI persistence failed.");
            Click(root,"config-back");Click(root,"new");Set(root,"name","write fixture");
            Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/lp");Click(root,"open-query");
            WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Click(root,"db-db");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Set(root,"sql-editor","SELECT * FROM point");
            Click(root,"configuration-import");WaitFor(root,dispatcher,timeout.Token,"导入预览：新增 0");
            AssertSingleDialogHeading(root,"连接导入预览");
            Require(FindOrNull(root.RootElement,"config-import-confirm") is null&&FindOrNull(root.RootElement,"configuration-import-lines") is null,"Empty import has a useless merge action/list.");
            Require(FindOrNull(root.RootElement,"sql-editor") is not null&&store.Load().Items.Count==2,"Import preview suspended query or changed data.");
            Click(root,"config-back");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT * FROM point","Cancel import lost editor.");
            Click(root,"menu-manage-write");AssertSingleDialogHeading(root,"数据写入 / Line Protocol");
            Set(root,"write-measurement","point");Set(root,"write-value","9007199254740993");Click(root,"write-type-Integer");
            Click(root,"write-point-preview");WaitFor(root,dispatcher,timeout.Token,"预览验证通过：1 个点");
            Require(writes.IsEmpty&&root.RootElement.TextContent.Contains("9007199254740993i"),"Preview sent or changed Int64.");
            Set(root,"write-confirm-target","wrong/rp");Click(root,"write-confirm");Require(writes.IsEmpty,"Wrong target wrote point.");
            Set(root,"write-confirm-target","db/autogen");Click(root,"write-confirm");WaitFor(root,dispatcher,timeout.Token,"写入完成：服务器确认 1 点");
            Require(writes.Count==1,"Point did not write once.");
            Click(root,"write-file-preview");WaitFor(root,dispatcher,timeout.Token,"预览验证通过：2 个点");
            Set(root,"write-confirm-target","db/autogen");Click(root,"write-confirm");
            WaitFor(root,dispatcher,timeout.Token,"当前批次最多 1 点结果未知");
            Require(writes.Count==3&&writes.Last().Contains("batch value=2i"),"Batch partial failure accounting/retry wrong.");
            Click(root,"back-to-query");Click(root,"close-session");
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(timeout.IsCancellationRequested){}
            Directory.Delete(dir,true);
        }
    }
    private static async Task ServeWriteAsync(TcpListener listener,ConcurrentQueue<string> writes,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            using var client=await listener.AcceptTcpClientAsync(token);await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");int length=0;
            for(var line=await reader.ReadLineAsync(token);!string.IsNullOrEmpty(line);line=await reader.ReadLineAsync(token))
                if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);
            string body="";if(length>0){var chars=new char[length];int at=0;while(at<length){int n=await reader.ReadAsync(chars.AsMemory(at),token);if(n==0)throw new EndOfStreamException();at+=n;}body=new string(chars);}
            string response;string code="200 OK";
            if(first.Contains("GET /lp/query?db=db&q=SHOW MEASUREMENTS"))response="""{"results":[{"series":[{"columns":["name"],"values":[["point"]]}]}]}""";
            else if(first.Contains("GET /lp/query?q=SHOW DATABASES"))response="""{"results":[{"series":[{"columns":["name"],"values":[["db"]]}]}]}""";
            else if(first.Contains("GET /lp/query?db=db&q=SHOW RETENTION POLICIES ON \"db\""))response="""{"results":[{"series":[{"columns":["name"],"values":[["autogen"]]}]}]}""";
            else if(first=="POST /lp/write?db=db&rp=autogen&precision=ns HTTP/1.1")
            {
                writes.Enqueue(body);
                if(writes.Count<=2){code="204 No Content";response="";}
                else{code="400 Bad Request";response="""{"error":"partial write"}""";}
            }
            else throw new InvalidOperationException("Unexpected write/config request.");
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {code}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response)}\r\nConnection: close\r\n\r\n{response}"),token);
        }
    }
}
