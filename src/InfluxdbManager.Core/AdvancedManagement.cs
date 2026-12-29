using System.Globalization;

namespace InfluxdbManager.Core;

/// <summary>Literal equality only, deliberately limited to values interpreted identically by both parsers.</summary>
public sealed record SeriesTagEquals
{
    public string Key { get; }
    public string Value { get; }
    public SeriesTagEquals(string key, string value)
    {
        SafeAtom(key); SafeAtom(value);
        if (key.Equals("time",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Time is not a tag filter.");
        Key=key; Value=value;
    }
    internal static void SafeAtom(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length>256 ||
            text.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.' or ':' or '@')))
            throw new ArgumentException("Ambiguous target or literal.");
    }
    internal string Predicate => InfluxHttpClient.QuoteIdentifier(Key) + " = '" + Value + "'";
}

public sealed class SeriesSelection
{
    public const int MaxTags=8;
    public string Database { get; }
    public string Measurement { get; }
    public IReadOnlyList<SeriesTagEquals> Tags { get; }
    public SeriesSelection(string database, string measurement, IEnumerable<SeriesTagEquals>? tags = null)
    {
        SeriesTagEquals.SafeAtom(database); SeriesTagEquals.SafeAtom(measurement);
        var items=(tags ?? []).Take(MaxTags+1).ToArray();
        if(items.Length>MaxTags || items.Any(t=>t is null) || items.Select(t=>t.Key).Distinct(StringComparer.Ordinal).Count()!=items.Length)
            throw new ArgumentException("Invalid tag predicates.");
        Database=database; Measurement=measurement; Tags=Array.AsReadOnly(items);
    }
    internal string FromWhere => " FROM " + InfluxHttpClient.QuoteIdentifier(Measurement) +
        (Tags.Count==0 ? "" : " WHERE " + string.Join(" AND ",Tags.Select(t=>t.Predicate)));
}

/// <summary>One exact series key as reported by SHOW SERIES, limited to literals that mean
/// the same thing in both supported parsers. Any escaped or ambiguous form that cannot be
/// reduced to a typed predicate is rejected instead of being widened to a broader delete.</summary>
public sealed class SeriesKey
{
    public string Measurement { get; }
    public IReadOnlyList<SeriesTagEquals> Tags { get; }
    private SeriesKey(string measurement,IReadOnlyList<SeriesTagEquals> tags){Measurement=measurement;Tags=tags;}

    public static bool TryParse(string? key,out SeriesKey? value)
    {
        value=null;
        if(string.IsNullOrEmpty(key)||key.Length>4096)return false;
        var parts=new List<string>();var part=new System.Text.StringBuilder();
        for(int i=0;i<key.Length;i++)
        {
            char c=key[i];
            if(c=='\\')
            {
                if(++i>=key.Length)return false;
                char next=key[i];
                // InfluxDB escapes commas, equal signs, spaces and backslashes in a series key.
                if(next is not (',' or '=' or ' ' or '\\'))return false;
                part.Append(next);
            }
            else if(c==','){parts.Add(part.ToString());part.Clear();}
            else part.Append(c);
        }
        parts.Add(part.ToString());
        if(parts.Count<1||parts.Count>SeriesSelection.MaxTags+1)return false;
        string measurement=parts[0];
        if(measurement.Length==0)return false;
        var tags=new List<SeriesTagEquals>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach(string text in parts.Skip(1))
            {
                int equals=text.IndexOf('=');
                if(equals<=0||equals==text.Length-1)return false;
                var tag=new SeriesTagEquals(text[..equals],text[(equals+1)..]);
                if(!seen.Add(tag.Key))return false;
                tags.Add(tag);
            }
            _=new SeriesSelection("database",measurement,tags);
        }
        catch(ArgumentException){return false;}
        value=new SeriesKey(measurement,Array.AsReadOnly(tags.ToArray()));
        return true;
    }
}

public enum RollupAggregate { Mean, Sum, Min, Max, Count, First, Last }

/// <summary>A single typed aggregate expression. Never accepts raw SQL.</summary>
public sealed record RollupField
{
    public string Field { get; }
    public string TargetField { get; }
    public RollupAggregate Aggregate { get; }
    public RollupField(string field,string targetField,RollupAggregate aggregate)
    {
        SeriesTagEquals.SafeAtom(field);SeriesTagEquals.SafeAtom(targetField);
        if(field.Equals("time",StringComparison.OrdinalIgnoreCase)||targetField.Equals("time",StringComparison.OrdinalIgnoreCase)||!Enum.IsDefined(aggregate))
            throw new ArgumentException("Invalid rollup field or aggregate.");
        Field=field;TargetField=targetField;Aggregate=aggregate;
    }
    internal string Expr => Aggregate.ToString().ToUpperInvariant()+"("+InfluxHttpClient.QuoteIdentifier(Field)+") AS "+InfluxHttpClient.QuoteIdentifier(TargetField);
}

/// <summary>One source, one destination, same explicitly selected database; aggregates retain all tags.</summary>
public sealed class RollupDefinition
{
    public const int MaxFields=8;
    public string Database { get; }
    public string SourcePolicy { get; }
    public string SourceMeasurement { get; }
    public string Field => Fields[0].Field;
    public string TargetPolicy { get; }
    public string TargetMeasurement { get; }
    public string TargetField => Fields[0].TargetField;
    public int BucketSeconds { get; }
    public RollupAggregate Aggregate => Fields[0].Aggregate;
    public IReadOnlyList<RollupField> Fields {get;}
    public RollupDefinition(string database,string sourcePolicy,string sourceMeasurement,string field,
        string targetPolicy,string targetMeasurement,string targetField,int bucketSeconds,RollupAggregate aggregate)
        :this(database,sourcePolicy,sourceMeasurement,targetPolicy,targetMeasurement,bucketSeconds,[new(field,targetField,aggregate)]){}
    public RollupDefinition(string database,string sourcePolicy,string sourceMeasurement,
        string targetPolicy,string targetMeasurement,int bucketSeconds,IEnumerable<RollupField> fields)
    {
        foreach(var name in new[]{database,sourcePolicy,sourceMeasurement,targetPolicy,targetMeasurement})
            SeriesTagEquals.SafeAtom(name);
        if (sourcePolicy==targetPolicy && sourceMeasurement==targetMeasurement)
            throw new ArgumentException("Source and target measurements must differ.");
        ArgumentNullException.ThrowIfNull(fields);
        var items=fields.Take(MaxFields+1).ToArray();
        if(bucketSeconds is <1 or >604800||items.Length is <1 or >MaxFields||items.Any(f=>f is null)||
            items.Select(f=>f.TargetField).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=items.Length)
            throw new ArgumentException("Invalid rollup interval, field count or duplicate target field.");
        Database=database;SourcePolicy=sourcePolicy;SourceMeasurement=sourceMeasurement;
        TargetPolicy=targetPolicy;TargetMeasurement=targetMeasurement;BucketSeconds=bucketSeconds;
        Fields=Array.AsReadOnly(items);
    }
    private string Source => Qualified(SourcePolicy,SourceMeasurement);
    private string Target => Qualified(TargetPolicy,TargetMeasurement);
    private string Qualified(string rp,string m) => string.Join(".",new[]{Database,rp,m}.Select(InfluxHttpClient.QuoteIdentifier));
    private string Expr => string.Join(", ",Fields.Select(f=>f.Expr));
    private string Group => " GROUP BY time(" + BucketSeconds.ToString(CultureInfo.InvariantCulture) + "s),* fill(none)";
    internal string Body => "SELECT "+Expr+" INTO "+Target+" FROM "+Source+Group;
    internal string Backfill(DateTimeOffset start,DateTimeOffset end,bool preview)
    {
        long a=start.ToUnixTimeSeconds(),b=end.ToUnixTimeSeconds();
        if (start.ToUnixTimeMilliseconds()%1000!=0 || end.ToUnixTimeMilliseconds()%1000!=0 ||
            start.Ticks%TimeSpan.TicksPerSecond!=0 || end.Ticks%TimeSpan.TicksPerSecond!=0 ||
            a<0 || b<=a || end>DateTimeOffset.UtcNow || (b-a)>31L*86400 || (b-a)/BucketSeconds>10000 ||
            a%BucketSeconds!=0 || b%BucketSeconds!=0)
            throw new ArgumentException("Backfill requires historical UTC bucket-aligned whole seconds, up to 31 days and 10000 buckets.");
        var from=checked(a*1_000_000_000L).ToString(CultureInfo.InvariantCulture);
        var to=checked(b*1_000_000_000L).ToString(CultureInfo.InvariantCulture);
        return "SELECT "+Expr+(preview?"":" INTO "+Target)+" FROM "+Source+
            " WHERE time >= "+from+" AND time < "+to+Group+(preview?" LIMIT 20 SLIMIT 10":"");
    }
}

public sealed record ContinuousQueryInfo(string Database,string Name,string Query,string? Every=null,string? For=null,string? LastRun=null);
public sealed record ManagementResult(long? Written);
