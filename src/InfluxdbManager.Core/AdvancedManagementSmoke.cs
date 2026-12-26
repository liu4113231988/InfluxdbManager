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
    }
    private static void Require(bool condition,string text){if(!condition)throw new InvalidOperationException(text);}
}
