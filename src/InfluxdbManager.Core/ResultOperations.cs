using System.Globalization;
using System.Runtime.CompilerServices;
namespace InfluxdbManager.Core;

public readonly record struct ResultRowRef(int Batch,int Row);
public enum ResultTimeMode { Raw,Utc,Local,EpochNanoseconds,EpochMilliseconds }

/// <summary>Presentation only. Original values are always used for copy/export.</summary>
public static class ResultTime
{
    public static string Display(ResultValue value,ResultTimeMode mode,int limit=70)
    {
        if(mode==ResultTimeMode.Raw||value.Value is not{} raw)return value.DisplayText(limit);
        // Only unambiguous RFC3339 timestamps (or explicit nanosecond numbers in a time column).
        long ns;
        try
        {
            if(value.Kind==ResultValueKind.Number)
            {if(!long.TryParse(raw,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out ns))return value.DisplayText(limit);}
            else if(value.Kind==ResultValueKind.String)
            {
                if(raw.Length<20||raw[10]!='T')return value.DisplayText(limit);
                int zone=raw.EndsWith('Z')?raw.Length-1:raw.IndexOfAny(['+','-'],19);
                if(zone<19)return value.DisplayText(limit);
                string seconds=raw[..19]+raw[zone..];int nanos=0;
                if(zone>19)
                {
                    if(raw[19]!='.')return value.DisplayText(limit);
                    string fraction=raw[20..zone];if(fraction.Length is<1 or>9||!fraction.All(char.IsAsciiDigit))return value.DisplayText(limit);
                    nanos=int.Parse(fraction.PadRight(9,'0'),CultureInfo.InvariantCulture);
                }
                if(!DateTimeOffset.TryParseExact(seconds,seconds.EndsWith('Z')?"yyyy-MM-dd'T'HH:mm:ss'Z'":"yyyy-MM-dd'T'HH:mm:sszzz",
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var stamp))return value.DisplayText(limit);
                // At the minimum valid epoch, whole seconds times 1e9 are below Int64.MinValue
                // even though adding the positive fractional part brings the exact result into range.
                ns=checked((long)((Int128)stamp.ToUnixTimeSeconds()*1_000_000_000+nanos));
            }
            else return value.DisplayText(limit);
            if(mode==ResultTimeMode.EpochNanoseconds)return ns.ToString(CultureInfo.InvariantCulture);
            if(mode==ResultTimeMode.EpochMilliseconds)
            {
                decimal millis=ns/1_000_000m;
                return millis.ToString("0.######",CultureInfo.InvariantCulture);
            }
            long sec=Math.DivRem(ns,1_000_000_000,out long rest);if(rest<0){sec--;rest+=1_000_000_000;}
            var date=DateTimeOffset.FromUnixTimeSeconds(sec);
            if(mode==ResultTimeMode.Local)date=date.ToLocalTime();
            string result=date.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+"."+rest.ToString("D9",CultureInfo.InvariantCulture)+(mode==ResultTimeMode.Utc?"Z":date.ToString("zzz",CultureInfo.InvariantCulture));
            return new ResultValue(ResultValueKind.String,result).DisplayText(limit);
        }
        catch(ArgumentException){return value.DisplayText(limit);}
        catch(OverflowException){return value.DisplayText(limit);}
    }
}

/// <summary>Immutable row references are resolved only against the captured preview or sealed disk cache.</summary>
public sealed class SelectionSource
{
    private readonly QueryResultSpool? _cache;
    private readonly IReadOnlyList<QueryStreamChunk> _pages;
    private readonly ResultRowRef[] _rows;
    public int RowCount=>_rows.Length;
    public SelectionSource(QueryResultSpool? cache,IReadOnlyList<QueryStreamChunk> pages,IEnumerable<ResultRowRef> rows)
    {
        _cache=cache;_pages=pages.ToArray();_rows=rows.Distinct().OrderBy(r=>r.Batch).ThenBy(r=>r.Row).Take(10001).ToArray();
        if(_rows.Length is<1 or>10000)throw new ArgumentException("Select 1–10000 rows.");
        int count=cache?.PageCount??_pages.Count;
        if(_rows.Any(r=>r.Batch<0||r.Batch>=count||r.Row<0))throw new ArgumentException("Invalid row selection.");
    }
    public async IAsyncEnumerable<QueryStreamChunk> ReadAsync(bool clipboard=false,[EnumeratorCancellation] CancellationToken token=default)
    {
        long chars=0,cells=0;
        foreach(var group in _rows.GroupBy(r=>r.Batch))
        {
            token.ThrowIfCancellationRequested();
            var chunk=_cache is null?_pages[group.Key]:await _cache.ReadPageAsync(group.Key,token).ConfigureAwait(false);
            var page=chunk.Page;var selected=new List<IReadOnlyList<ResultValue>>();
            chars+=page.Columns.Sum(c=>(long)c.Length)+chunk.Tags.Sum(t=>(long)(t.Key.Length+t.Value.Length));
            foreach(var row in group)
            {
                if(row.Row>=page.RowCount)throw new InvalidDataException("Selected row no longer exists.");
                var values=Enumerable.Range(0,page.Columns.Count).Select(c=>page.GetValue(row.Row,c)).ToArray();
                selected.Add(values);chars+=values.Sum(v=>(long)(v.Value?.Length??0));cells+=values.Length;
                if(clipboard&&(chars>1_000_000||cells>100_000))throw new InvalidDataException("Clipboard selection too large; export instead.");
            }
            yield return chunk with{Page=new QueryResultPage(page.Columns,selected)};
        }
    }
    public async Task<string> ClipboardTextAsync(QueryExportFormat format,CancellationToken token=default)
    {
        string file=Path.Combine(Path.GetTempPath(),"influx-selected-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            await QueryExport.WriteAsync(ReadAsync(true,token),file,format,false,token:token).ConfigureAwait(false);
            if(new FileInfo(file).Length>2*1024*1024)throw new InvalidDataException("Clipboard selection too large; export instead.");
            return await File.ReadAllTextAsync(file,token).ConfigureAwait(false);
        }
        finally{if(File.Exists(file))File.Delete(file);}
    }
}

/// <summary>Stable display-only sorting within a bounded page; never alters the stored row identity.</summary>
public static class ResultSort
{
    private sealed record Numeric(bool Negative,string Digits,long Magnitude)
    {
        public static Numeric? Read(string text)
        {
            int pos=0;bool neg=text.StartsWith('-');if(neg)pos++;
            int exponentAt=text.IndexOfAny(['e','E'],pos);int end=exponentAt<0?text.Length:exponentAt;
            long exp=0;if(exponentAt>=0&&!long.TryParse(text.AsSpan(exponentAt+1),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out exp))
                return null;
            int dot=text.IndexOf('.',pos,end-pos);int integerLength=(dot<0?end:dot)-pos;
            string digits=text[pos..end].Replace(".","",StringComparison.Ordinal);
            if(digits.Length==0||!digits.All(char.IsAsciiDigit))return null;
            int first=0;while(first<digits.Length&&digits[first]=='0')first++;
            if(first==digits.Length)return new(false,"0",0);
            long magnitude;
            try{magnitude=checked(exp+integerLength-first);}catch(OverflowException){return null;}
            return new(neg,digits[first..].TrimEnd('0'),magnitude);
        }
        public int Compare(Numeric other)
        {
            if(Digits=="0")return other.Digits=="0"?0:other.Negative?1:-1;
            if(other.Digits=="0")return Negative?-1:1;
            if(Negative!=other.Negative)return Negative?-1:1;
            int cmp=Magnitude.CompareTo(other.Magnitude);
            if(cmp==0)for(int i=0;i<Math.Max(Digits.Length,other.Digits.Length);i++)
            {char a=i<Digits.Length?Digits[i]:'0',b=i<other.Digits.Length?other.Digits[i]:'0';cmp=a.CompareTo(b);if(cmp!=0)break;}
            return Negative?-cmp:cmp;
        }
    }
    public static int[] Order(QueryResultPage page,int column,bool descending)
    {
        if(column<0||column>=page.Columns.Count)throw new ArgumentOutOfRangeException(nameof(column));
        var values=Enumerable.Range(0,page.RowCount).Select(r=>page.GetValue(r,column)).ToArray();
        var nums=values.Select(v=>v.Kind==ResultValueKind.Number?Numeric.Read(v.Value??""):null).ToArray();
        int Compare(int a,int b)
        {
            var x=values[a];var y=values[b];int cmp=x.Kind.CompareTo(y.Kind);
            if(cmp==0)
            {
                if(nums[a] is{} n)cmp=nums[b] is{} m?n.Compare(m):-1;
                else if(nums[b] is not null)cmp=1;
                else cmp=StringComparer.Ordinal.Compare(x.Value,y.Value);
            }
            if(descending)cmp=-Math.Sign(cmp);
            return cmp!=0?cmp:a.CompareTo(b);
        }
        var ordered=Enumerable.Range(0,page.RowCount).ToArray();Array.Sort(ordered,Compare);return ordered;
    }
}
