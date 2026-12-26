using InfluxdbManager.Core;

internal static class RealMetadataFixture
{
    internal static async Task VerifyAsync(int port,bool mini)
    {
        using var admin=new InfluxHttpClient(new("fixture",$"http://127.0.0.1:{port}",UserName:"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        string db="metadata_fixture_"+Guid.NewGuid().ToString("N"),measurement="metadata_probe";
        await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db));
        try
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()*1_000_000;
            string lp=string.Join("\n",Enumerable.Range(0,205).Select(i=>$"{measurement},site=s{i:D3},tag{i:D3}=yes field{i:D3}={i}i {now+i}"));
            using var plan=await PreparedLineProtocol.FromTextAsync(lp,WritePrecision.Nanoseconds);
            var result=await admin.WriteLineProtocolAsync(db,"autogen",plan);
            if(!result.Complete||result.AcceptedPoints!=205)throw new Exception("Metadata fixture write failed.");
            using var scoped=new InfluxHttpClient(new("fixture",$"http://127.0.0.1:{port}",db,"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
            async Task Verify(Func<int,Task<QueryResultPage>> read,int count,int column,Func<int,string> expected)
            {
                var first=await read(0);var next=await read(200);var empty=await read(400);
                if(first.RowCount!=200||next.RowCount!=count-200||empty.RowCount!=0)
                    throw new Exception($"Broken metadata pagination: {first.RowCount}/{next.RowCount}/{empty.RowCount}.");
                var actual=new[]{first,next}.SelectMany(p=>Enumerable.Range(0,p.RowCount).Select(r=>p.GetValue(r,column).Value)).ToHashSet();
                if(actual.Count!=count||!actual.SetEquals(Enumerable.Range(0,count).Select(expected)))throw new Exception("Metadata pages lost or duplicated rows.");
            }
            await Verify(o=>scoped.ListFieldKeysPageAsync(db,measurement,o),205,0,i=>$"field{i:D3}");
            await Verify(o=>scoped.ListTagKeysPageAsync(db,measurement,o),206,0,i=>i==205?"site":$"tag{i:D3}");
            await Verify(o=>scoped.ListTagValuesPageAsync(db,measurement,"site",o),205,1,i=>$"s{i:D3}");
            await Verify(o=>scoped.ListMeasurementSeriesPageAsync(db,measurement,o),205,0,i=>$"{measurement},site=s{i:D3},tag{i:D3}=yes");
            try{await scoped.ListTagKeysPageAsync("allowed_db",measurement,200);throw new Exception("Paged metadata bypassed scope.");}
            catch(InvalidOperationException){}
            Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} metadata pages (205 fields, 206 tags, 205 values/Series), exact union, empty tail, scoped isolation.");
        }
        finally{await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db));}
    }
}
