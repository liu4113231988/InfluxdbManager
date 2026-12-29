using System.Net.Http.Headers;
using System.Text;
using InfluxdbManager.Core;

/// <summary>Destructive test commands only against the fresh loopback instances launched by fixture scripts.</summary>
internal static class RealManagementFixture
{
    internal static async Task VerifyAsync(int port, bool mini, string? readToken = null)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        string url = $"http://127.0.0.1:{port}";
        using var admin = new InfluxHttpClient(new("fixture",url,UserName:"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        var ping = await admin.PingAsync();
        Require(mini ? ping.Version == "0.11.0.0" : ping.Version == "1.12.3", "Unexpected backend version.");
        // Refuse any endpoint not populated with the exact test fixture.
        Require((await admin.ListDatabasesAsync()).Contains("allowed_db") &&
                (await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount == 1,
                "Fixture sentinel absent.");
        using var reader = mini
            ? new InfluxHttpClient(new("fixture",url,"allowed_db",UseToken:true,MiniInflux:true),readToken,true)
            : new InfluxHttpClient(new("fixture",url,"allowed_db","fixture_reader"),"fixture_reader_pw",true);
        Require((await reader.ProbeConfiguredDatabaseAsync()).Contains("fixture_measurement"), "Reader metadata failed.");
        try
        {
            await reader.ExecuteManagementAsync(ManagementCommand.DropMeasurement("allowed_db","fixture_measurement"));
            throw new Exception("Reader mutation allowed.");
        }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) { }
        Require((await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount == 1, "Denied mutation altered sentinel.");
        try
        {
            await reader.ExecuteManagementAsync(ManagementCommand.DropFilteredSeries(new("allowed_db","fixture_measurement",[new("site","alpha")])));
            throw new Exception("Reader filtered DROP allowed.");
        }
        catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) {}
        var deniedRollup=new RollupDefinition("allowed_db","autogen","fixture_measurement","value","autogen","denied_output","avg",60,RollupAggregate.Mean);
        var deniedEnd=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60*60);
        try
        {
            await reader.ExecuteManagementAsync(ManagementCommand.Backfill(deniedRollup,deniedEnd.AddMinutes(-1),deniedEnd));
            throw new Exception("Reader backfill allowed.");
        }
        catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError) {}
        Require((await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount==1 &&
            (await admin.ReadMeasurementPreviewAsync("allowed_db","denied_output")).RowCount==0,"Denied advanced mutation altered data.");

        string db = "manager_fixture_" + Guid.NewGuid().ToString("N");
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"fixture_rp","30d",1));
            throw new Exception("CREATE RP implicitly created a database.");
        }
        catch (InfluxClientException ex) when (ex.Failure is InfluxFailure.TargetMissing or InfluxFailure.ServerError or InfluxFailure.HttpStatus) { }
        Require(!(await admin.ListDatabasesAsync()).Contains(db),"CREATE RP implicitly created a database.");
        await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db));
        Require((await admin.ListDatabasesAsync()).Contains(db), "CREATE DATABASE not persisted.");
        try { await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db)); throw new Exception("Stale duplicate database accepted."); }
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.TargetExists) {}
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"fixture_rp","30d",1,mini ? null : "1h",true));
            try { await admin.ExecuteManagementAsync(ManagementCommand.CreateRetentionPolicy(db,"fixture_rp","30d",1)); throw new Exception("Duplicate RP create allowed."); }
            catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.TargetExists) { }
            if (mini)
            {
                try { await admin.ExecuteManagementAsync(ManagementCommand.AlterRetentionPolicy(db,"fixture_rp","60d",2,"1h")); throw new Exception("MiniInflux advanced management falsely supported."); }
                catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.Unsupported) { }
            }
            var rp = await admin.ListRetentionPoliciesAsync(db);
            Require(Has(rp,"name","fixture_rp") && Has(rp,"default","true","fixture_rp"),"CREATE RP/default not persisted.");
            await admin.ExecuteManagementAsync(ManagementCommand.AlterRetentionPolicy(db,"fixture_rp","60d",1,mini ? null : "2h"));
            var changed = await admin.ListRetentionPoliciesAsync(db);
            Require(!Value(rp,"duration","fixture_rp").Equals(Value(changed,"duration","fixture_rp"),StringComparison.Ordinal) &&
                (mini || !Value(rp,"shardGroupDuration","fixture_rp").Equals(Value(changed,"shardGroupDuration","fixture_rp"),StringComparison.Ordinal)),
                "ALTER RP duration or shard duration unchanged.");
            using var raw = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect=false, UseProxy=false });
            raw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture_admin:fixture_admin_pw")));
            long nowNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000 + 123;
            using var response = await raw.PostAsync(url + "/write?db=" + db + "&rp=fixture_rp&precision=ns",
                new StringContent($"first,site=a value=9007199254740993i {nowNs}\nsecond,site=b value=2i\nkeep,site=c value=3i"));
            response.EnsureSuccessStatusCode();
            using var otherRp = await raw.PostAsync(url + "/write?db=" + db + "&rp=autogen",
                new StringContent("first,site=other value=4i"));
            otherRp.EnsureSuccessStatusCode();
            var first = await admin.ReadMeasurementPreviewAsync(db,"first");
            Require(first.RowCount == 1 && first.GetValue(0,Array.IndexOf(first.Columns.ToArray(),"value")).Value == "9007199254740993", "Int64 precision lost.");
            var streamed = new List<QueryStreamChunk>();
            await foreach (var chunk in admin.ExecuteReadOnlyAsync(db,"SELECT value FROM first")) streamed.Add(chunk);
            Require(streamed.Sum(x=>x.Page.RowCount)==1,"Real chunked query lost data.");
            var chunkPage = streamed.Single(x=>x.Page.RowCount==1).Page;
            Require(chunkPage.GetValue(0,Array.IndexOf(chunkPage.Columns.ToArray(),"value")).Value=="9007199254740993",
                "Chunked query lost exact Int64.");
            // Validate nanosecond preservation rather than converting to DateTime's 100ns precision.
            var epoch = first.GetValue(0,Array.IndexOf(first.Columns.ToArray(),"time")).Value!;
            var expectedIso = DateTimeOffset.FromUnixTimeMilliseconds(nowNs/1_000_000).ToString("yyyy-MM-dd'T'HH:mm:ss.fff",System.Globalization.CultureInfo.InvariantCulture) + "000123Z";
            Require(epoch == expectedIso || epoch == nowNs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Buffered timestamp lost nanoseconds: " + epoch);
            var streamedTime = chunkPage.GetValue(0,Array.IndexOf(chunkPage.Columns.ToArray(),"time")).Value!;
            Require(streamedTime == expectedIso || streamedTime == nowNs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Chunked timestamp lost nanoseconds: " + streamedTime);
            await admin.ExecuteManagementAsync(ManagementCommand.DropMeasurementSeries(db,"first"));
            Require((await admin.ReadMeasurementPreviewAsync(db,"first")).RowCount == 0 &&
                    (await admin.ReadMeasurementPreviewAsync(db,"second")).RowCount == 1, "DROP SERIES target isolation failed.");
            int rowsOtherRp = 0;
            await foreach(var chunk in admin.ExecuteReadOnlyAsync(db,"SELECT value FROM \"autogen\".\"first\""))
                rowsOtherRp += chunk.Page.RowCount;
            Require(rowsOtherRp == 0, "DROP SERIES left data in another RP.");
            await admin.ExecuteManagementAsync(ManagementCommand.DropMeasurement(db,"second"));
            Require((await admin.ReadMeasurementPreviewAsync(db,"second")).RowCount == 0 &&
                    (await admin.ReadMeasurementPreviewAsync(db,"keep")).RowCount == 1, "DROP MEASUREMENT target isolation failed.");
            await VerifyAdvancedAsync(admin,raw,url,db,mini);
            await admin.ExecuteManagementAsync(ManagementCommand.AlterRetentionPolicy(db,"autogen","INF",1,makeDefault:true));
            await admin.ExecuteManagementAsync(ManagementCommand.DropRetentionPolicy(db,"fixture_rp"));
            Require(!Has(await admin.ListRetentionPoliciesAsync(db),"name","fixture_rp"), "DROP RP not persisted.");
        }
        finally { await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db)); }
        Require(!(await admin.ListDatabasesAsync()).Contains(db) &&
            (await admin.ReadMeasurementPreviewAsync("allowed_db","fixture_measurement")).RowCount == 1, "DROP DATABASE isolation failed.");
        Console.WriteLine($"PASS: {(mini ? "MiniInflux v0.11.0" : "InfluxDB 1.12.3")} typed POST database/RP/default/measurement/series lifecycle, reader denial, exact Int64 and sentinel isolation.");
    }

    private static async Task VerifyAdvancedAsync(InfluxHttpClient admin,HttpClient raw,string url,string db,bool mini)
    {
        async Task Write(string data,string rp="fixture_rp")
        {
            using var response=await raw.PostAsync(url+"/write?db="+db+"&rp="+rp+"&precision=ns",new StringContent(data));
            response.EnsureSuccessStatusCode();
        }
        await Write(string.Join("\n",Enumerable.Range(0,205).Select(i=>$"many,site=s{i:D3} value=1i")));
        var all=new SeriesSelection(db,"many");
        Require((await admin.ListDatabaseSeriesPageAsync(db)).RowCount==200 && (await admin.ListDatabaseSeriesPageAsync(db,200)).RowCount>=5,"Database Series pagination failed.");
        Require((await admin.ListSeriesPageAsync(all)).RowCount==200 &&
            (await admin.ListSeriesPageAsync(all,200)).RowCount==5,"Series paging failed.");
        var browse=await admin.BrowseSeriesAsync(db,all);
        Require(browse.Keys.Count==205&&!browse.HasMore&&browse.Keys.Distinct().Count()==205,"Series virtual browse truncated legacy 200 rows.");
        for(int batch=0;batch<6;batch++)
            await Write(string.Join("\n",Enumerable.Range(batch*1000,1000).Select(i=>$"large,site=s{i:D5} value=1i")));
        var large=await admin.BrowseSeriesAsync(db,new(db,"large"));
        var directory=await admin.ReadMeasurementSeriesAsync(db,"large");
        Require(directory.Items.Count==6000&&!directory.HasMore&&directory.Items.Contains("large,site=s05999"),"Full Series directory failed across backend batches.");
        Require(large.Keys.Count==6000&&!large.HasMore&&large.Keys.Distinct().Count()==6000&&large.Keys.Contains("large,site=s05999"),"Series virtual browse failed across backend batches.");
        await Write("exact,site=a,zone=x value=1i\nexact,site=a,zone=y value=2i\nexact,site=b,zone=x value=3i");
        await Write("exact,site=a,zone=x value=4i\nexact,site=b,zone=x value=5i","autogen");
        var filter=new SeriesSelection(db,"exact",[new("site","a"),new("zone","x")]);
        Require((await admin.ListSeriesPageAsync(filter)).RowCount==1,"Filtered Series preview mismatch.");
        var filteredBrowse=await admin.BrowseSeriesAsync(db,filter);
        Require(filteredBrowse.Keys.Count==1&&filteredBrowse.Keys[0]=="exact,site=a,zone=x"&&!filteredBrowse.HasMore,"Filtered virtual Series selection mismatch.");
        await admin.ExecuteManagementAsync(ManagementCommand.DropFilteredSeries(filter));
        Require((await admin.ListSeriesPageAsync(filter)).RowCount==0 &&
                (await admin.ListSeriesPageAsync(new(db,"exact"))).RowCount==2,"Filtered DROP SERIES affected wrong tags.");
        // The original single-row UI generated a broad equality predicate.
        // A superset tag set is a DIFFERENT Series, but matches that same predicate.
        await Write("keyguard,site=a value=1i\nkeyguard,site=a,zone=x value=2i\nkeyguard,site=b value=3i");
        var shared=new SeriesSelection(db,"keyguard",[new("site","a")]);
        Require((await admin.ListSeriesPageAsync(shared)).RowCount==2,"Fixture must contain both subset and superset Series.");
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.DropSelectedSeries(db,"keyguard,site=a"));
            throw new Exception("Ambiguous selected Series accepted.");
        }
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.AmbiguousTarget){}
        Require((await admin.ListSeriesPageAsync(new(db,"keyguard"))).RowCount==3,"Ambiguous selection deleted data.");
        await admin.ExecuteManagementAsync(ManagementCommand.DropSelectedSeries(db,"keyguard,site=a,zone=x"));
        var remaining=await admin.BrowseSeriesAsync(db,new(db,"keyguard"));
        Require(remaining.Keys.Count==2&&remaining.Keys.Contains("keyguard,site=a")&&remaining.Keys.Contains("keyguard,site=b"),
            "Guarded selected-key delete damaged another Series.");
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.DropSelectedSeries(db,"keyguard,site=a,zone=x"));
            throw new Exception("Deleted selected key accepted.");
        }
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.TargetMissing){}
        await Write("keygone,site=a,zone=x value=1i");
        try
        {
            await admin.ExecuteManagementAsync(ManagementCommand.DropSelectedSeries(db,"keygone,site=a"));
            throw new Exception("Single matching but different key accepted.");
        }
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.TargetMissing){}
        Require((await admin.ListSeriesPageAsync(new(db,"keygone"))).RowCount==1,"Missing selected key deleted its superset.");
        Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} guarded selected Series: ambiguous and missing keys refused, unrelated Series retained.");
        long bucket=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60*60-120;
        long ns=bucket*1_000_000_000L;
        await Write($"samples,site=a value=2i,quality=10i {ns+1_000_000_000}\nsamples,site=a value=4i,quality=20i {ns+2_000_000_000}\nsamples,site=b value=8i,quality=7i {ns+3_000_000_000}\nsamples,site=a value=99i,quality=999i {ns+60_000_000_000}");
        var cq=new RollupDefinition(db,"fixture_rp","samples","autogen","cq_output",60,[new("value","avg",RollupAggregate.Mean),new("quality","total",RollupAggregate.Sum),new("value","n",RollupAggregate.Count)]);
        var create=ManagementCommand.CreateContinuousQuery("fixture_cq",cq,60,120);
        await admin.ExecuteManagementAsync(create);
        var listed=await admin.ListContinuousQueriesAsync(db);
        Require(listed.Any(c=>c.Name=="fixture_cq"&&c.Query.Contains("cq_output")),"CQ creation/list mismatch.");
        var stored=listed.Single(c=>c.Name=="fixture_cq");
        Require(StoredRollupParser.TryParse(stored,out var fromCq)&&fromCq.Fields.SequenceEqual(cq.Fields)&&
            fromCq.SourcePolicy==cq.SourcePolicy&&fromCq.TargetPolicy==cq.TargetPolicy&&fromCq.BucketSeconds==60&&
            fromCq.TargetMeasurement=="cq_output","Real stored CQ parser did not preserve aggregate definition: "+stored.Query);
        try { await admin.ExecuteManagementAsync(create); throw new Exception("Duplicate CQ accepted."); }
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.TargetExists) {}
        await admin.ExecuteManagementAsync(ManagementCommand.DropContinuousQuery(db,"fixture_cq"));
        Require(!(await admin.ListContinuousQueriesAsync(db)).Any(c=>c.Name=="fixture_cq"),"CQ drop failed.");
        // Real scheduler exercise: create a 1-second CQ and write a new point after setup.
        var scheduled=new RollupDefinition(db,"fixture_rp","scheduled_source","autogen","scheduled_output",1,[new("value","avg",RollupAggregate.Mean),new("quality","total",RollupAggregate.Sum)]);
        await admin.ExecuteManagementAsync(ManagementCommand.CreateContinuousQuery("scheduled_cq",scheduled,1,20));
        try
        {
            long stamp=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()*1_000_000;
            await Write($"scheduled_source,site=scheduled value=17i,quality=31i {stamp}");
            bool saw=false;
            for(int attempt=0;attempt<24&&!saw;attempt++)
            {
                await Task.Delay(1000);
                await foreach(var part in admin.ExecuteReadOnlyAsync(db,"SELECT avg,total FROM \"autogen\".\"scheduled_output\" GROUP BY site"))
                {
                    int col=Array.IndexOf(part.Page.Columns.ToArray(),"avg");
                    int total=Array.IndexOf(part.Page.Columns.ToArray(),"total");
                    if(col>=0&&total>=0&&part.Tags.Any(t=>t.Key=="site"&&t.Value=="scheduled"))
                        for(int row=0;row<part.Page.RowCount;row++)if(part.Page.GetValue(row,col).Value=="17"&&part.Page.GetValue(row,total).Value=="31")saw=true;
                }
            }
            Require(saw,"CQ was defined but scheduler output not observed.");
        }
        finally { await admin.ExecuteManagementAsync(ManagementCommand.DropContinuousQuery(db,"scheduled_cq")); }

        var rollup=new RollupDefinition(db,"fixture_rp","samples","value","autogen","backfilled","avg",60,RollupAggregate.Mean);
        var start=DateTimeOffset.FromUnixTimeSeconds(bucket);var end=start.AddMinutes(1);
        var preview=await admin.PreviewRollupAsync(rollup,start,end);
        Require(preview.Sum(c=>c.Page.RowCount)==2,"Backfill preview did not preserve both tag series.");
        var result=await admin.ExecuteManagementAsync(ManagementCommand.Backfill(rollup,start,end));
        var rows=new List<string>();
        await foreach(var chunk in admin.ExecuteReadOnlyAsync(db,"SELECT avg FROM \"autogen\".\"backfilled\" GROUP BY site"))
        {
            int col=Array.IndexOf(chunk.Page.Columns.ToArray(),"avg");
            if(col>=0) for(int r=0;r<chunk.Page.RowCount;r++) rows.Add(chunk.Page.GetValue(r,col).Value!);
        }
        Require(rows.OrderBy(x=>x).SequenceEqual(new[]{"3","8"}),"Backfill wrong output (includes end or lost tags): "+string.Join(",",rows));
        var reused=new RollupDefinition(db,fromCq!.SourcePolicy,fromCq.SourceMeasurement,fromCq.TargetPolicy,"backfilled_multi",fromCq.BucketSeconds,fromCq.Fields);
        var multiplePreview=await admin.PreviewRollupAsync(reused,start,end);
        var expected=new Dictionary<string,string[]>{{"a",["3","30","2"]},{"b",["8","7","1"]}};
        void VerifyMulti(IEnumerable<QueryStreamChunk> chunks)
        {
            var observed=new HashSet<string>();
            foreach(var part in chunks)
            {
                if(part.Page.RowCount==0)continue;
                var site=part.Tags.Single(t=>t.Key=="site").Value;
                Require(expected.TryGetValue(site,out var values)&&observed.Add(site)&&part.Page.RowCount==1,"Multi-field Series/tag/time range mismatch.");
                var cols=new[]{"avg","total","n"}.Select(n=>Array.IndexOf(part.Page.Columns.ToArray(),n)).ToArray();
                Require(cols.All(c=>c>=0)&&cols.Select(c=>part.Page.GetValue(0,c).Value).SequenceEqual(values!),"Multi-field aggregate values differ.");
            }
            Require(observed.SetEquals(expected.Keys),"Missing aggregate series.");
        }
        VerifyMulti(multiplePreview);
        var multiple=await admin.ExecuteManagementAsync(ManagementCommand.Backfill(reused,start,end));
        var actual=new List<QueryStreamChunk>();
        await foreach(var part in admin.ExecuteReadOnlyAsync(db,"SELECT avg,total,n FROM \"autogen\".\"backfilled_multi\" GROUP BY site"))actual.Add(part);
        VerifyMulti(actual);
        Require(multiple.Written is null or 2,"Multi-field write count is not point count.");
        Console.WriteLine("PASS: "+(mini?"MiniInflux":"InfluxDB")+" stored CQ round-trip, multi-field CQ scheduler, preview/actual three-field half-open backfill and two tags.");
        Console.WriteLine("PASS: "+(mini?"MiniInflux":"InfluxDB")+" 205-Series legacy pagination and 6000-Series virtual browse, AND-filtered cross-RP drop, CQ create/list/duplicate/scheduled execution/drop and two-series half-open backfill. Written="+result.Written);
    }

    private static string Value(QueryResultPage page,string col,string name)
    {
        int n = Array.IndexOf(page.Columns.ToArray(),"name"), c = Array.IndexOf(page.Columns.ToArray(),col);
        if (n < 0 || c < 0) throw new Exception("Missing RP column: " + col);
        for (int r=0;r<page.RowCount;r++) if (page.GetValue(r,n).Value==name) return page.GetValue(r,c).Value ?? "";
        throw new Exception("Missing RP: " + name);
    }
    private static bool Has(QueryResultPage page,string col,string value,string? policy=null)
    {
        if (policy is not null) return Value(page,col,policy)==value;
        int c = Array.IndexOf(page.Columns.ToArray(),col);
        return c>=0 && Enumerable.Range(0,page.RowCount).Any(r=>page.GetValue(r,c).Value==value);
    }
    private static void Require(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
}
