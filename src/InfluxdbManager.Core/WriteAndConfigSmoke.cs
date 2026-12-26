using System.Net;
using System.Text;
namespace InfluxdbManager.Core;
internal static class WriteAndConfigSmoke
{
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> f):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>f(request,token);}
    internal static async Task VerifyAsync()
    {
        string temp=Path.Combine(Path.GetTempPath(),"influx-write-config-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            var point=LineProtocol.Point("测 点",[new("site","a,b")],[("int",PointFieldType.Integer,"9007199254740993"),("f",PointFieldType.Float,"3.5"),("label",PointFieldType.String,"a \"b\" \\ c"),("ok",PointFieldType.Boolean,"true")],1700000000000000123,WritePrecision.Nanoseconds);
            Require(point.Contains("9007199254740993i")&&point.Contains("site=a\\,b")&&point.EndsWith("1700000000000000123"),"Point serialization.");
            foreach(var line in new[]{"m f=1i,x","m f=1i,f=2i","m,k=a,k=b f=1i","m f=NaN","m f=9223372036854775808i","m f=\"unterminated","m f=1i 9223372036854775807","m f=1i 123 more","m f=2u"})
            {
                try{using var rejected=await PreparedLineProtocol.FromTextAsync(line,WritePrecision.Nanoseconds);throw new Exception("Invalid LP accepted.");}
                catch(InvalidDataException){}
            }
            string path=Path.Combine(temp,"import.lp");
            await File.WriteAllTextAsync(path,"# comment\r\n"+point+"\r\n\r\nm f=2i 1700000000000000124\nm f=3i 1700000000000000125",new UTF8Encoding(true));
            using var plan=await PreparedLineProtocol.FromFileAsync(path,WritePrecision.Nanoseconds);
            Require(plan.Points==3&&plan.Preview.Count==3,"File parse count.");
            await File.WriteAllTextAsync(path,"other f=999i");
            int requests=0;
            using(var client=new InfluxHttpClient(new("fixture","https://example.invalid/proxy","db","reader"),"secret",false,null,new Handler(async(request,token)=>
            {
                if(request.Method==HttpMethod.Get)
                    return new(HttpStatusCode.OK){Content=new StringContent("""{"results":[{"series":[{"columns":["name","shardGroupDuration"],"values":[["rp","1h"]]}]}]}""")};
                requests++;Require(request.RequestUri!.AbsolutePath=="/proxy/write"&&request.RequestUri.Query=="?db=db&rp=rp&precision=ns","Wrong write target.");
                string data=await request.Content!.ReadAsStringAsync(token);
                Require(!data.Contains("999i"),"Source mutation changed staged plan.");
                if(requests==1){Require(data.Contains(point)&&data.Contains("m f=2i"),"First batch mismatch.");return new(HttpStatusCode.NoContent);}
                return new(HttpStatusCode.BadRequest){Content=new StringContent("partial write: secret")};
            })))
            {
                var result=await client.WriteLineProtocolAsync("db","rp",plan,2);
                Require(!result.Complete&&result.AcceptedPoints==2&&result.AcceptedBatches==1&&result.UncertainPoints==1&&requests==2&&!result.Failure!.Contains("secret"),"Partial write accounting.");
                try{await client.WriteLineProtocolAsync("other","rp",plan);throw new Exception("Cross scope write.");}catch(InvalidOperationException){}
            }
            var store=new ConnectionStore(Path.Combine(temp,"connections.json"));
            var original=new SavedConnection(Guid.NewGuid(),new("A","http://localhost:8086","db","reader"));
            var saved=store.Save([original],"");
            string backup=Path.Combine(temp,"new-format.json");
            await ConnectionArchive.ExportAsync(backup,saved.Items);
            var exported=await ConnectionArchive.ReadAsync(backup);
            Require(exported.Single()==original.Profile,"Archive roundtrip.");
            var collision=new ConnectionProfile("A","https://test.invalid",UseToken:true,MiniInflux:true);
            var merge=ConnectionArchive.Plan(saved,[collision]);Require(merge.Added.Count==1&&merge.Renamed==1&&merge.Items[0]==original,"Merge overwrite or conflict.");
            var merged=store.Save(merge.Items,merge.BaseRevision);
            var again=ConnectionArchive.Plan(merged,[collision]);Require(again.Added.Count==0&&again.Skipped==1,"Repeated import duplicates.");
            try{await ConnectionArchive.ExportAsync(backup,merged.Items);throw new Exception("Export overwrote.");}catch(IOException){}
            Require((await ConnectionArchive.ReadAsync(backup)).Single()==original.Profile,"Original export replaced.");
            await File.WriteAllTextAsync(Path.Combine(temp,"old.json"),"""{"Version":1,"Items":[]}""");
            try{await ConnectionArchive.ReadAsync(Path.Combine(temp,"old.json"));throw new Exception("Old format accepted.");}catch(InvalidDataException){}
            var settings=new SettingsStore(Path.Combine(temp,"settings.json"));var snapshot=settings.Load();
            var changed=new ManagerSettings(UiTheme.Dark,30,15,40,500,45);var savedSettings=settings.Save(changed,snapshot.Revision);
            Require(settings.Load().Settings==changed,"Settings not persisted.");
            try{settings.Save(new(),snapshot.Revision);throw new Exception("Stale settings overwrote.");}catch(InvalidOperationException){}
            try{settings.Save(new(WriteBatchPoints:5001),savedSettings.Revision);throw new Exception("Invalid settings saved.");}catch(ArgumentException){}
            Require(settings.Load().Settings==changed,"Settings changed after refusal.");
        }
        finally{Directory.Delete(temp,true);}
    }
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
