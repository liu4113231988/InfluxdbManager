using System.Globalization;

namespace InfluxdbManager.Core;

/// <summary>A narrow, portable same-database RP-qualified SELECT, not a general qualified-query parser.</summary>
public static class RetentionQuery
{
    private const string Prefix="SELECT * FROM \"";
    private const string Middle="\".\"";
    private const string Suffix="\" ORDER BY time DESC LIMIT ";
    public const int MaxLimit=100_000;

    private static bool SafeName(string name)=>name.Length is >0 and <=256&&
        name.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-');

    public static string Create(string policy,string measurement,int limit=200)
    {
        if(!SafeName(policy)||!SafeName(measurement)||limit is <1 or >MaxLimit)
            throw new ArgumentException("Unsupported RP/measurement identifier or query limit.");
        return Prefix+policy+Middle+measurement+Suffix+limit.ToString(CultureInfo.InvariantCulture);
    }

    // Only the exact canonical grammar is admitted for scoped connections. No database
    // component, escapes, regex, subquery, extra clause or second statement can enter it.
    public static bool TryParse(string query,out string policy)
    {
        policy="";
        if(!query.StartsWith(Prefix,StringComparison.Ordinal))return false;
        int middle=query.IndexOf(Middle,Prefix.Length,StringComparison.Ordinal);
        if(middle<0)return false;
        int start=middle+Middle.Length;
        int end=query.IndexOf(Suffix,start,StringComparison.Ordinal);
        if(end<0)return false;
        string rp=query[Prefix.Length..middle],measurement=query[start..end];
        if(!SafeName(rp)||!SafeName(measurement)||
            !int.TryParse(query.AsSpan(end+Suffix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int limit)||
            limit is <1 or >MaxLimit||query!=Create(rp,measurement,limit))return false;
        policy=rp;
        return true;
    }
}
