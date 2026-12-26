using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace InfluxdbManager.Core;

public enum PointFieldType { Integer, Float, Boolean, String }
public enum WritePrecision { Nanoseconds, Microseconds, Milliseconds, Seconds }

public static class LineProtocol
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    internal static string Precision(WritePrecision p)=>p switch
    {WritePrecision.Nanoseconds=>"ns",WritePrecision.Microseconds=>"u",WritePrecision.Milliseconds=>"ms",WritePrecision.Seconds=>"s",_=>throw new ArgumentException("Precision.")};
    internal static void ValidateTimestamp(long value,WritePrecision precision)
    {
        try
        {
            long scale=precision switch{WritePrecision.Nanoseconds=>1,WritePrecision.Microseconds=>1000,WritePrecision.Milliseconds=>1_000_000,WritePrecision.Seconds=>1_000_000_000,_=>throw new ArgumentException("Precision.")};
            long ns=checked(value*scale);if(ns<=long.MinValue+1||ns>=long.MaxValue)throw new ArgumentException("Timestamp range.");
        }
        catch(OverflowException){throw new ArgumentException("Timestamp overflow.");}
    }
    private static string Escape(string value,bool equals)
    {
        if(string.IsNullOrEmpty(value)||value.Any(c=>char.IsControl(c)||c=='"'||c=='\uFEFF'))throw new ArgumentException("Invalid identifier.");
        if(value.Length>4096)throw new ArgumentException("Identifier too long.");
        var result=value.Replace("\\","\\\\").Replace(" ","\\ ").Replace(",","\\,");
        return equals?result.Replace("=","\\="):result;
    }
    public static string Point(string measurement,IEnumerable<KeyValuePair<string,string>> tags,
        IEnumerable<(string Key,PointFieldType Type,string Value)> fields,long? timestamp,WritePrecision precision)
    {
        string name=Escape(measurement,false);if(name.StartsWith('#'))throw new ArgumentException("Comment-like measurement.");
        var tagArray=tags.Take(257).ToArray();var values=fields.Take(257).ToArray();
        if(tagArray.Length>256||values.Length is <1 or >256)throw new ArgumentException("Tag/field count.");
        if(tagArray.Select(t=>t.Key).Distinct(StringComparer.Ordinal).Count()!=tagArray.Length||
            values.Select(f=>f.Key).Distinct(StringComparer.Ordinal).Count()!=values.Length)throw new ArgumentException("Duplicate keys.");
        string FieldValue((string Key,PointFieldType Type,string Value) f)
        {
            string v=f.Value;
            return f.Type switch
            {
                PointFieldType.Integer when long.TryParse(v,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long n)=>n.ToString(CultureInfo.InvariantCulture)+"i",
                PointFieldType.Float when double.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)&&double.IsFinite(n)=>n.ToString("R",CultureInfo.InvariantCulture),
                PointFieldType.Boolean when bool.TryParse(v,out bool b)=>b?"true":"false",
                PointFieldType.String when !v.Any(char.IsControl)=>"\""+v.Replace("\\","\\\\").Replace("\"","\\\"")+"\"",
                _=>throw new ArgumentException("Invalid field value.")
            };
        }
        string line=name+string.Concat(tagArray.Select(t=>","+Escape(t.Key,true)+"="+Escape(t.Value,true)))+" "+
            string.Join(",",values.Select(f=>Escape(f.Key,true)+"="+FieldValue(f)));
        if(timestamp is long time){ValidateTimestamp(time,precision);line+=" "+time.ToString(CultureInfo.InvariantCulture);}
        ValidateLine(line,precision);
        return line;
    }

    // Validate a conservative common InfluxDB/MiniInflux subset; keep original valid literal bytes.
    // No coercion or stripping of field values. Escaping is interpreted only for lexical validation.
    public static bool ValidateLine(string line,WritePrecision precision)
    {
        if(line.Length==0||line.StartsWith('#'))return false;
        if(line.Length>65536||line.Any(c=>char.IsControl(c)||c=='\uFEFF'))throw new ArgumentException("Line too long or contains controls.");
        var sections=Split(line,' ',true);
        if(sections.Count is <2 or >3||sections.Any(string.IsNullOrEmpty))throw new ArgumentException("Expected measurement/tagset, fields, optional timestamp.");
        var head=Split(sections[0],',',false);if(head.Count>257)throw new ArgumentException("Too many tags.");
        _=Identifier(head[0],false);
        var keys=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in head.Skip(1))
        {
            var pair=Split(item,'=',false);
            if(pair.Count!=2||!keys.Add(Identifier(pair[0],true)))throw new ArgumentException("Invalid/duplicate tag.");
            _=Identifier(pair[1],true);
        }
        keys.Clear();var fields=Split(sections[1],',',true);
        if(fields.Count is <1 or >256)throw new ArgumentException("Invalid field count.");
        foreach(var item in fields)
        {
            var pair=Split(item,'=',true);
            if(pair.Count!=2||!keys.Add(Identifier(pair[0],true)))throw new ArgumentException("Invalid/duplicate field.");
            string v=pair[1];
            if(v.Length==0)throw new ArgumentException("Empty field.");
            if(v[0]=='"')
            {
                if(v.Length<2||v[^1]!='"')throw new ArgumentException("Unclosed string.");
                for(int i=1;i<v.Length-1;i++)
                {
                    if(v[i]=='\\'){if(++i>=v.Length-1||v[i] is not ('\\' or '"'))throw new ArgumentException("Invalid string escape.");}
                    else if(v[i]=='"')throw new ArgumentException("Unexpected string quote.");
                }
            }
            else if(v.EndsWith('i'))
            {if(!long.TryParse(v.AsSpan(0,v.Length-1),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))throw new ArgumentException("Invalid Int64.");}
            else if(v is "t" or "T" or "true" or "True" or "TRUE" or "f" or "F" or "false" or "False" or "FALSE"){}
            else if(!double.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out double number)||!double.IsFinite(number))
                throw new ArgumentException("Invalid/unsupported field literal.");
        }
        if(sections.Count==3)
        {
            if(!long.TryParse(sections[2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long time))throw new ArgumentException("Invalid timestamp.");
            ValidateTimestamp(time,precision);
        }
        return true;
    }
    private static List<string> Split(string text,char separator,bool quoted)
    {
        var parts=new List<string>();int start=0;bool inside=false;
        for(int i=0;i<text.Length;i++)
        {
            char ch=text[i];
            if(ch=='\\'){if(++i>=text.Length)throw new ArgumentException("Trailing escape.");continue;}
            if(ch=='"'){if(!quoted)throw new ArgumentException("Unexpected quote.");inside=!inside;}
            else if(ch==separator&&!inside)
            {parts.Add(text[start..i]);start=i+1;if(parts.Count>1024)throw new ArgumentException("Too many parts.");}
        }
        if(inside)throw new ArgumentException("Unclosed quote.");
        parts.Add(text[start..]);return parts;
    }
    private static string Identifier(string raw,bool equals)
    {
        if(raw.Length==0||raw.Length>8192)throw new ArgumentException("Empty/long identifier.");
        var text=new StringBuilder();
        for(int i=0;i<raw.Length;i++)
        {
            char c=raw[i];
            if(c=='\\')
            {
                if(++i>=raw.Length||raw[i] is not ('\\' or ' ' or ',' or '=')||!equals&&raw[i]=='=')throw new ArgumentException("Invalid identifier escape.");
                text.Append(raw[i]);
            }
            else
            {
                if(c is ' ' or ',' or '"' || equals&&c=='=')throw new ArgumentException("Unescaped identifier separator.");
                text.Append(c);
            }
        }
        return text.ToString();
    }
    internal static UTF8Encoding Encoding=>Utf8;
}

/// <summary>Validated immutable disk snapshot, built without sending data. One bounded batch at a time.</summary>
public sealed class PreparedLineProtocol:IDisposable
{
    public const long MaxBytes=256L*1024*1024;
    public const int MaxPoints=2_000_000;
    private readonly FileStream _file;
    private int _reading;
    private PreparedLineProtocol(FileStream file,WritePrecision precision,int points,long bytes,IReadOnlyList<string> preview,bool literalBackslash)
    {_file=file;Precision=precision;Points=points;Bytes=bytes;Preview=preview;HasLiteralBackslash=literalBackslash;}
    public WritePrecision Precision{get;}
    public int Points{get;}
    public long Bytes{get;}
    public IReadOnlyList<string> Preview{get;}
    public bool HasLiteralBackslash{get;}

    public static async Task<PreparedLineProtocol> FromTextAsync(string text,WritePrecision precision,CancellationToken token=default)
    {
        if(text.Length>1024*1024)throw new InvalidDataException("Text exceeds 1 Mi characters; use file import.");
        using var input=new MemoryStream(LineProtocol.Encoding.GetBytes(text));
        return await PrepareAsync(input,precision,token).ConfigureAwait(false);
    }
    public static async Task<PreparedLineProtocol> FromFileAsync(string path,WritePrecision precision,CancellationToken token=default)
    {
        if(!Path.IsPathFullyQualified(path))throw new ArgumentException("Local file required.");
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(file.Length>MaxBytes)throw new InvalidDataException("File exceeds 256 MiB.");
        return await PrepareAsync(file,precision,token).ConfigureAwait(false);
    }
    private static async Task<PreparedLineProtocol> PrepareAsync(Stream input,WritePrecision precision,CancellationToken token)
    {
        _=LineProtocol.Precision(precision);
        string temp=Path.Combine(Path.GetTempPath(),"influx-lp-"+Guid.NewGuid().ToString("N")+".tmp");
        var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
        try
        {
            using var reader=new StreamReader(input,LineProtocol.Encoding,false,8192,true);
            using var writer=new StreamWriter(output,LineProtocol.Encoding,65536,true){NewLine="\n"};
            var preview=new List<string>();var line=new StringBuilder();var buffer=new char[8192];
            int points=0,lineNumber=0;long bytes=0,inputChars=0;bool first=true,literalBackslash=false;
            async Task FinishLine()
            {
                lineNumber++;string value=line.ToString();line.Clear();
                if(value.EndsWith('\r'))value=value[..^1];
                bool valid;
                try{valid=LineProtocol.ValidateLine(value,precision);}
                catch(ArgumentException){throw new InvalidDataException($"Line Protocol 第 {lineNumber} 行无效（不回显数据）。");}
                if(!valid)return;
                literalBackslash |= value.Contains("\\\\",StringComparison.Ordinal);
                points++;bytes+=LineProtocol.Encoding.GetByteCount(value)+1;
                if(points>MaxPoints||bytes>MaxBytes)throw new InvalidDataException("Import exceeds point or byte limit.");
                if(preview.Count<5)preview.Add(value.Length<=300?value:value[..299]+"…");
                await writer.WriteLineAsync(value.AsMemory(),token).ConfigureAwait(false);
            }
            while(true)
            {
                int n=await reader.ReadAsync(buffer,token).ConfigureAwait(false);if(n==0)break;
                inputChars+=n;if(inputChars>MaxBytes)throw new InvalidDataException("Input exceeds limit.");
                for(int i=0;i<n;i++)
                {
                    char c=buffer[i];if(first){first=false;if(c=='\uFEFF')continue;}
                    if(c=='\n')await FinishLine().ConfigureAwait(false);
                    else{if(line.Length>=65537)throw new InvalidDataException($"Line Protocol 第 {lineNumber+1} 行过长。");line.Append(c);}
                }
            }
            if(line.Length>0)await FinishLine().ConfigureAwait(false);
            await writer.FlushAsync(token).ConfigureAwait(false);
            if(points==0)throw new InvalidDataException("No valid points.");
            output.Position=0;
            return new(output,precision,points,bytes,preview.AsReadOnly(),literalBackslash);
        }
        catch{output.Dispose();throw;}
    }
    internal async IAsyncEnumerable<(byte[] Data,int Points)> Batches(int maxPoints,[EnumeratorCancellation] CancellationToken token)
    {
        if(maxPoints is <1 or >5000)throw new ArgumentOutOfRangeException(nameof(maxPoints));
        if(Interlocked.Exchange(ref _reading,1)!=0)throw new InvalidOperationException("Import already executing.");
        try
        {
            _file.Position=0;using var reader=new StreamReader(_file,LineProtocol.Encoding,false,8192,true);
            using var batch=new MemoryStream();int count=0;
            while(await reader.ReadLineAsync(token).ConfigureAwait(false) is{} line)
            {
                byte[] data=LineProtocol.Encoding.GetBytes(line);
                if(count>0&&(count>=maxPoints||batch.Length+data.Length+1>4*1024*1024))
                {yield return (batch.ToArray(),count);batch.SetLength(0);count=0;}
                batch.Write(data);batch.WriteByte(10);count++;
            }
            if(count>0)yield return (batch.ToArray(),count);
        }
        finally{Volatile.Write(ref _reading,0);}
    }
    public void Dispose()=>_file.Dispose();
}

public sealed record LineWriteResult(int AcceptedPoints,int AcceptedBatches,int UncertainPoints,string? Failure)
{
    public bool Complete=>Failure is null;
}
