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
            var allKeys=await scoped.ReadTagKeysAsync(db,measurement);
            var allValues=await scoped.ReadTagValuesAsync(db,measurement,"site");
            var allSeries=await scoped.ReadMeasurementSeriesAsync(db,measurement);
            if(allKeys.HasMore||allKeys.Items.Count!=206||!allKeys.Items.Contains("tag204")||
                allValues.HasMore||allValues.Items.Count!=205||!allValues.Items.Contains("s204")||
                allSeries.HasMore||allSeries.Items.Count!=205)
                throw new Exception("Full directory lost rows or reported an incomplete result.");

            await Verify(o=>scoped.ListMeasurementSeriesPageAsync(db,measurement,o),205,0,i=>$"{measurement},site=s{i:D3},tag{i:D3}=yes");
            try{await scoped.ListTagKeysPageAsync("allowed_db",measurement,200);throw new Exception("Paged metadata bypassed scope.");}
            catch(InvalidOperationException){}
            // Server-side literal search must reach measurements outside the first tree page.
            string searchLp=string.Join("\n",Enumerable.Range(0,205).Select(i=>$"needle.find{i:D3} v=1i {now+i}"))+
                $"\nneedleXfind v=1i {now}\nsample_NEEDLE.find v=1i {now}\nslash/abc v=1i {now}";
            using(var searchPlan=await PreparedLineProtocol.FromTextAsync(searchLp,WritePrecision.Nanoseconds))
                if(!(await admin.WriteLineProtocolAsync(db,"autogen",searchPlan)).Complete)throw new Exception("Search fixture write failed.");
            var searchFirst=await scoped.SearchMeasurementsPageAsync(db,"needle.find");
            var searchNext=await scoped.SearchMeasurementsPageAsync(db,"needle.find",200);
            if(searchFirst.Count!=200||searchNext.Count!=6||searchFirst.Concat(searchNext).Distinct().Count()!=206||
                !searchNext.Contains("sample_NEEDLE.find")||searchFirst.Concat(searchNext).Contains("needleXfind"))
                throw new Exception("Search paging or literal regex escaping failed.");
            if((await scoped.SearchMeasurementsPageAsync(db,"slash/abc")).Single()!="slash/abc"||
                (await scoped.SearchMeasurementsPageAsync(db,"no-such-measurement")).Count!=0)
                throw new Exception("Measurement slash/no-match search failed.");
            try{await scoped.SearchMeasurementsPageAsync("allowed_db","needle");throw new Exception("Search bypassed scope.");}
            catch(InvalidOperationException){}
            try{await scoped.SearchMeasurementsPageAsync(db,"x; DROP DATABASE allowed_db");throw new Exception("Search accepted SQL delimiter.");}
            catch(ArgumentException){}
            Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} literal case-insensitive measurement search (206 matches, pagination, regex/slash escaped, no match, scope/payload rejected).");
            // Same measurement, distinct values and tags in explicit/default RPs.
            await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"rp2","7d",1));
            using(var defaults=await PreparedLineProtocol.FromTextAsync($"rp_same,site=default value=1i {now}\nrp_only_default value=3i {now}",WritePrecision.Nanoseconds))
                if(!(await admin.WriteLineProtocolAsync(db,"autogen",defaults)).Complete)throw new Exception("Default RP write failed.");
            using(var alternate=await PreparedLineProtocol.FromTextAsync($"rp_same,site=alternate value=2i {now}",WritePrecision.Nanoseconds))
                if(!(await admin.WriteLineProtocolAsync(db,"rp2",alternate)).Complete)throw new Exception("Alternate RP write failed.");
            async Task<List<QueryResultPage>> ReadRp(string policy,string measure,InfluxHttpClient? reader=null)
            {
                var sql=RetentionQuery.Create(policy,measure);
                var pages=new List<QueryResultPage>();
                await foreach(var chunk in (reader??scoped).ExecuteReadOnlyAsync(db,sql))pages.Add(chunk.Page);
                return pages;
            }
            foreach(var (policy,value,site) in new[]{("autogen","1","default"),("rp2","2","alternate")})
            {
                var pages=await ReadRp(policy,"rp_same");
                var row=pages.Single(p=>p.RowCount==1);
                if(pages.Sum(p=>p.RowCount)!=1||row.GetValue(0,Array.IndexOf(row.Columns.ToArray(),"value")).Value!=value||
                    row.GetValue(0,Array.IndexOf(row.Columns.ToArray(),"site")).Value!=site)throw new Exception("RP data leaked into another policy.");
            }
            if(!mini)await admin.ExecuteUserChangeAsync(new(UserOperation.Grant,"fixture_reader",db,DatabasePrivilege.Read));
            using(var restricted=mini?new InfluxHttpClient(new("fixture",$"http://127.0.0.1:{port}",db,UseToken:true,MiniInflux:true),Environment.GetEnvironmentVariable("FIXTURE_READ_TOKEN"),true):
                new InfluxHttpClient(new("fixture",$"http://127.0.0.1:{port}",db,"fixture_reader"),"fixture_reader_pw",true))
            {
                if((await restricted.SearchMeasurementsPageAsync(db,"needle.find")).Count!=200)throw new Exception("Reader measurement search failed.");
                var pages=await ReadRp("rp2","rp_same",restricted);
                var row=pages.Single(p=>p.RowCount==1);
                if(row.GetValue(0,Array.IndexOf(row.Columns.ToArray(),"value")).Value!="2")throw new Exception("Reader RP selection failed.");
            }
            if((await ReadRp("rp2","rp_only_default")).Sum(p=>p.RowCount)!=0)throw new Exception("Wrong RP returned default data.");
            try{await ReadRp("missing","rp_same");throw new Exception("Missing RP not detected.");}
            catch(InfluxClientException e)when(e.Failure==InfluxFailure.TargetMissing){}
            try{await foreach(var _ in scoped.ExecuteReadOnlyAsync("allowed_db",RetentionQuery.Create("rp2","rp_same"))){}throw new Exception("RP scope bypass.");}
            catch(InvalidOperationException){}
            Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} explicit same-db RP queries, exact values, empty other-RP measurement, missing policy, scope guard.");
            Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} metadata pages (205 fields, 206 tags, 205 values/Series), exact union, empty tail, scoped isolation.");
        }
        finally{await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db));}
    }
}
