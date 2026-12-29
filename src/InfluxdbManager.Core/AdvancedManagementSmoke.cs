namespace InfluxdbManager.Core;

internal static class AdvancedManagementSmoke
{
    internal static void Verify()
    {
        foreach(string value in new[]{"","a' OR 'x'='x","a>=b","a,b","a;b","/regex/","a WHERE b","a\\b","a\n"})
        {
            try{_ = new SeriesTagEquals("site",value);throw new Exception("Ambiguous tag literal allowed");}
            catch(ArgumentException){}
        }
        foreach(string key in new[]{"time","site=$foo","x>y","field name"})
        {
            try{_ = new SeriesTagEquals(key,"a");throw new Exception("Invalid tag key allowed");}
            catch(ArgumentException){}
        }
        try{_ = ManagementCommand.DropFilteredSeries(new("db","m"));throw new Exception("Unfiltered drop allowed");}
        catch(ArgumentException){}
        try{_ = new SeriesSelection("db","m",[new("site","a"),new("site","b")]);throw new Exception("Duplicate tag predicate allowed");}
        catch(ArgumentException){}
        var drop=ManagementCommand.DropFilteredSeries(new("db","测点",[new("site","a"),new("zone","01")]));
        Require(drop.Sql=="DROP SERIES FROM \"测点\" WHERE \"site\" = 'a' AND \"zone\" = '01'","Wrong typed Series SQL");
        Require(SeriesKey.TryParse("测点,site=a,zone=01",out var exact)&&exact!.Measurement=="测点"&&exact.Tags.Count==2&&
            exact.Tags[0].Key=="site"&&exact.Tags[0].Value=="a"&&exact.Tags[1].Key=="zone"&&exact.Tags[1].Value=="01",
            "Exact series key was not parsed.");
        var selected=ManagementCommand.DropSelectedSeries("db","测点,site=a,zone=01");
        Require(selected.Sql==drop.Sql&&selected.SelectedSeriesKey=="测点,site=a,zone=01"&&drop.SelectedSeriesKey is null,
            "Selected key must be bound to a distinct guarded command.");
        Require(SeriesKey.TryParse("m",out var untagged)&&untagged!.Measurement=="m"&&untagged.Tags.Count==0,
            "Untagged series key was rejected as malformed.");
        Require(!SeriesKey.TryParse("nosite=1",out _),"Tag-only text parsed as a series key.");
        foreach(string bad in new[]{"","m,","m,=a","m,site=","m,site=a,site=b","m,site=a\\,b","m,site=a\\=b",
            "m,site=a;DROP","m,time=1","m,site=a,bad","m,site="+new string('x',300),"m\\,x,site=a","m,site=a\\\\b"})
            Require(!SeriesKey.TryParse(bad,out _),"Ambiguous series key accepted: "+bad);
        Require(ManagementCommand.CreateRetentionPolicy("db","rp","30d",1,makeDefault:true).Destructive&&
            !ManagementCommand.CreateRetentionPolicy("db","rp","30d",1).Destructive,
            "Default retention policy creation must require destructive confirmation.");
        var rollup=new RollupDefinition("db","rp","m","value","archive","dest","avg",60,RollupAggregate.Mean);
        var cq=ManagementCommand.CreateContinuousQuery("cq",rollup,60,120);
        Require(cq.Sql=="CREATE CONTINUOUS QUERY \"cq\" ON \"db\" RESAMPLE EVERY 60s FOR 120s BEGIN SELECT MEAN(\"value\") AS \"avg\" INTO \"db\".\"archive\".\"dest\" FROM \"db\".\"rp\".\"m\" GROUP BY time(60s),* fill(none) END"&&cq.RequiresUnrestricted,"CQ DDL mismatch");
        foreach(var invalid in new[]{(60,30),(0,120),(-1,0)})
        {
            try{_ = ManagementCommand.CreateContinuousQuery("cq",rollup,invalid.Item1,invalid.Item2);throw new Exception("Invalid RESAMPLE");}
            catch(ArgumentException){}
        }
        try{_ = new RollupDefinition("db","rp","m","value","rp","m","avg",60,RollupAggregate.Mean);throw new Exception("Same source/target");}
        catch(ArgumentException){}
        var start=DateTimeOffset.FromUnixTimeSeconds(1700000040);
        var end=start.AddMinutes(1);
        var backfill=ManagementCommand.Backfill(rollup,start,end);
        Require(backfill.Sql.Contains("WHERE time >= 1700000040000000000 AND time < 1700000100000000000")&&backfill.Destructive,"Time-bound backfill mismatch");
        foreach(var invalid in new[]{(start.AddSeconds(1),end),(start,end.AddDays(32)),(start,start),(start,start.AddSeconds(1))})
        {
            try{_ = ManagementCommand.Backfill(rollup,invalid.Item1,invalid.Item2);throw new Exception("Unbounded or unaligned backfill");}
            catch(ArgumentException){}
        }
        Require(!rollup.Backfill(start,end,true).Contains(" INTO ",StringComparison.OrdinalIgnoreCase),"Preview mutates data");
        var supplied=new List<RollupField>{new("value","avg",RollupAggregate.Mean),new("quality","total",RollupAggregate.Sum),new("value","n",RollupAggregate.Count)};
        var multi=new RollupDefinition("db","rp","m","archive","dest",60,supplied);
        supplied.Clear();
        Require(multi.Fields.Count==3,"Rollup field list was mutable.");
        string expressions="MEAN(\"value\") AS \"avg\", SUM(\"quality\") AS \"total\", COUNT(\"value\") AS \"n\"";
        Require(multi.Backfill(start,end,false).StartsWith("SELECT "+expressions+" INTO ",StringComparison.Ordinal)&&
            multi.Backfill(start,end,true).StartsWith("SELECT "+expressions+" FROM ",StringComparison.Ordinal),"Multi-field SQL mismatch.");
        foreach(var invalid in new IEnumerable<RollupField>[] {[],[new("v","x",RollupAggregate.Sum),new("w","X",RollupAggregate.Max)],
            Enumerable.Range(0,9).Select(i=>new RollupField("v","f"+i,RollupAggregate.Count))})
        {
            try{_ = new RollupDefinition("db","rp","m","archive","dest",60,invalid);throw new Exception("Invalid rollup field set");}catch(ArgumentException){}
        }
        foreach(var bad in new[]{"time","x;DROP","x\"","x, y"})
        {try{_ = new RollupField("v",bad,RollupAggregate.Sum);throw new Exception("Invalid alias accepted");}catch(ArgumentException){}}
        var valid=ManagementCommand.CreateContinuousQuery("cq",multi,60,120).Sql;
        var canonical="CREATE CONTINUOUS QUERY cq ON db RESAMPLE EVERY 1m FOR 2m BEGIN SELECT mean(value) AS avg, sum(quality) AS total, count(value) AS n INTO db.archive.dest FROM db.rp.m GROUP BY time(1m), * fill(none) END";
        foreach(var sql in new[]{valid,canonical,multi.Body,canonical[(canonical.IndexOf("BEGIN ",StringComparison.Ordinal)+6)..^4].Replace("db.archive.dest","archive.dest").Replace("db.rp.m","rp.m")})
            Require(StoredRollupParser.TryParse(new("db","cq",sql),out var parsed)&&parsed.Backfill(start,end,false)==multi.Backfill(start,end,false),"Stored CQ did not round-trip.");
        foreach(var sql in new[]{canonical+"; DROP DATABASE db",canonical.Replace("ON db","ON other"),canonical.Replace("db.archive.dest","other.archive.dest"),
            canonical.Replace("GROUP BY","WHERE x=1 GROUP BY"),canonical.Replace("fill(none)","fill(0)"),canonical.Replace("AS total","AS avg"),
            canonical.Replace("time(1m)","time(100ms)"),canonical.Replace("db.rp.m","m"),canonical.Replace("sum(quality)","sum(*)"),
            canonical.Replace("mean(value)","0(value)"),canonical.Replace("mean(value)","mean(\"time\")"),canonical.Replace("AS n","AS time")})
            Require(!StoredRollupParser.TryParse(new("db","cq",sql),out _),"Unsafe stored CQ was accepted: "+sql);

    }
    private static void Require(bool condition,string text){if(!condition)throw new InvalidOperationException(text);}
}
