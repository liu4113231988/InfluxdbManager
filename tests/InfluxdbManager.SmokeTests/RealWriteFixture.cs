using InfluxdbManager.Core;
internal static class RealWriteFixture
{
    internal static async Task VerifyAsync(int port,bool mini,string? readerToken=null)
    {
        string url=$"http://127.0.0.1:{port}";
        using var admin=new InfluxHttpClient(new("fixture",url,UserName:"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        if(!(await admin.ListDatabasesAsync()).Contains("allowed_db"))throw new Exception("Missing fixture.");
        string db="write_fixture_"+Guid.NewGuid().ToString("N");
        await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db));
        try
        {
            long ns=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()*1_000_000+123;
            string line=LineProtocol.Point("write_sample",[new("site","a,b")],
                [("value",PointFieldType.Integer,"9007199254740993"),("ratio",PointFieldType.Float,"3.25"),("label",PointFieldType.String,mini?"中文 \"text\" path":"中文 \"text\" \\ path"),("ok",PointFieldType.Boolean,"true")],ns,WritePrecision.Nanoseconds);
            if(mini)
            {
                var unsafeLine=LineProtocol.Point("unsafe_backslash",[],[("label",PointFieldType.String,"a\\b")],ns,WritePrecision.Nanoseconds);
                using var unsafePlan=await PreparedLineProtocol.FromTextAsync(unsafeLine,WritePrecision.Nanoseconds);
                Require(unsafePlan.HasLiteralBackslash,"Backslash detection failed.");
                var refused=await admin.WriteLineProtocolAsync(db,"autogen",unsafePlan);
                Require(!refused.Complete&&refused.AcceptedPoints==0&&refused.UncertainPoints==0&&
                    (await admin.ReadMeasurementPreviewAsync(db,"unsafe_backslash")).RowCount==0,"MiniInflux unsafe escape was sent.");
                using var mislabeled=new InfluxHttpClient(new("fixture",url,UserName:"fixture_admin"),"fixture_admin_pw",true);
                var wrongPreset=await mislabeled.WriteLineProtocolAsync(db,"autogen",unsafePlan);
                Require(!wrongPreset.Complete&&wrongPreset.AcceptedPoints==0&&wrongPreset.UncertainPoints==0,"Incorrect preset bypassed escape protection.");
            }
            string path=Path.Combine(Path.GetTempPath(),"influx-real-lp-"+Guid.NewGuid().ToString("N")+".lp");
            try
            {
                await File.WriteAllTextAsync(path,"# comment\r\n"+line+"\r\nwrite_sample,site=c value=2i "+(ns+1)+"\nwrite_other value=3i "+(ns+2),new System.Text.UTF8Encoding(true));
                using var prepared=await PreparedLineProtocol.FromFileAsync(path,WritePrecision.Nanoseconds);
                var result=await admin.WriteLineProtocolAsync(db,"autogen",prepared,2);
                Require(result.Complete&&result.AcceptedPoints==3&&result.AcceptedBatches==2,"Batch write failed: "+result.Failure);
                var page=await admin.ReadMeasurementPreviewAsync(db,"write_sample");
                Require(page.RowCount==2,"Written rows mismatch.");
                int val=Array.IndexOf(page.Columns.ToArray(),"value"),label=Array.IndexOf(page.Columns.ToArray(),"label"),tag=Array.IndexOf(page.Columns.ToArray(),"site");
                int row=Enumerable.Range(0,page.RowCount).Single(r=>page.GetValue(r,val).Value=="9007199254740993");
                Require(page.GetValue(row,label).Value==(mini?"中文 \"text\" path":"中文 \"text\" \\ path")&&page.GetValue(row,tag).Value=="a,b","Escaped tag/string data changed: label="+page.GetValue(row,label).Value+" tag="+page.GetValue(row,tag).Value);
                int time=Array.IndexOf(page.Columns.ToArray(),"time");
                string exact=DateTimeOffset.FromUnixTimeMilliseconds(ns/1000000).ToString("yyyy-MM-dd'T'HH:mm:ss.fff",System.Globalization.CultureInfo.InvariantCulture)+"000123Z";
                Require(page.GetValue(row,time).Value==exact||page.GetValue(row,time).Value==ns.ToString(),"Timestamp precision lost.");
                var missing=await admin.WriteLineProtocolAsync(db,"missing_rp",prepared);
                Require(!missing.Complete&&missing.AcceptedPoints==0&&missing.UncertainPoints==0,"Implicit RP creation.");
                using var micro=await PreparedLineProtocol.FromTextAsync("micro value=5i "+(ns/1000),WritePrecision.Microseconds);
                var microResult=await admin.WriteLineProtocolAsync(db,"autogen",micro);
                Require(microResult.Complete&&(await admin.ReadMeasurementPreviewAsync(db,"micro")).RowCount==1,"Microsecond write failed: "+microResult.Failure);
            }
            finally{File.Delete(path);}
        }
        finally{await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db));}
        using var reader=mini?new InfluxHttpClient(new("fixture",url,"allowed_db",UseToken:true,MiniInflux:true),readerToken,true):
            new InfluxHttpClient(new("fixture",url,"allowed_db","fixture_reader"),"fixture_reader_pw",true);
        using var denied=await PreparedLineProtocol.FromTextAsync("write_denied value=1i",WritePrecision.Nanoseconds);
        var deniedResult=await reader.WriteLineProtocolAsync("allowed_db","autogen",denied);
        Require(!deniedResult.Complete&&deniedResult.AcceptedPoints==0&&(await admin.ReadMeasurementPreviewAsync("allowed_db","write_denied")).RowCount==0,"Reader wrote data.");
        Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} typed LP, UTF-8 file/batch, exact Int64/ns, escaped tags/strings, microseconds, missing RP and reader denial.");
    }
    private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
}
