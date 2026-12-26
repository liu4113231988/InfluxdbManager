using System.Text;

namespace InfluxdbManager.Core;

/// <summary>Logical result identity, independent of transport chunks. Retains only bounded metadata and page offsets, not rows.</summary>
public sealed class ResultSetIndex
{
    private const long MaxKeyChars = 16L * 1024 * 1024;
    private readonly Dictionary<string,int> _keys = new(StringComparer.Ordinal);
    private readonly List<ResultSetGroup> _groups = [];
    private readonly List<ResultSetPage> _pages = [];
    private long _keyChars;
    public IReadOnlyList<ResultSetGroup> Groups => _groups;
    public int PageCount => _pages.Count;
    public long RowCount { get; private set; }
    public ResultSetPage Page(int physicalIndex) => _pages[physicalIndex];

    internal void Add(QueryStreamChunk chunk)
    {
        if(_pages.Count>=QueryResultSpool.MaxPages)throw new InvalidDataException("Result page index limit exceeded.");
        var key=new StringBuilder();
        void Field(string? s)
        {
            if(s is null){key.Append("-1:");return;}
            key.Append(s.Length).Append(':').Append(s);
        }
        Field(chunk.StatementId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Field(chunk.SeriesName);
        Field(chunk.Tags.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach(var tag in chunk.Tags.OrderBy(x=>x.Key,StringComparer.Ordinal))
        {Field(tag.Key);Field(tag.Value);}
        Field(chunk.Page.Columns.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach(var column in chunk.Page.Columns)Field(column);
        var identity=key.ToString();
        if(!_keys.TryGetValue(identity,out int groupIndex))
        {
            if(_keyChars+identity.Length>MaxKeyChars)throw new InvalidDataException("Result set metadata limit exceeded.");
            groupIndex=_groups.Count;_keys.Add(identity,groupIndex);_keyChars+=identity.Length;
            var label=new ResultValue(ResultValueKind.String,chunk.SeriesName??"空结果").DisplayText(55);
            var tags=string.Join(", ",chunk.Tags.OrderBy(x=>x.Key,StringComparer.Ordinal).Take(6)
                .Select(x=>new ResultValue(ResultValueKind.String,x.Key).DisplayText(24)+"="+new ResultValue(ResultValueKind.String,x.Value).DisplayText(36)));
            _groups.Add(new(chunk.StatementId,label,tags,chunk.Page.Columns.Count));
        }
        var group=_groups[groupIndex];
        _pages.Add(new(groupIndex,group.Pages.Count,group.RowCount));
        group.Add(_pages.Count-1,chunk.Page.RowCount);
        RowCount+=chunk.Page.RowCount;
    }

    internal static ResultSetIndex From(IReadOnlyList<QueryStreamChunk> pages)
    {
        var index=new ResultSetIndex();
        foreach(var page in pages)index.Add(page);
        return index;
    }
}

public readonly record struct ResultSetPage(int GroupIndex,int PageIndex,long RowOffset);

public sealed class ResultSetGroup
{
    private readonly List<int> _pages=[];
    private readonly List<long> _starts=[];
    public IReadOnlyList<int> Pages=>_pages;
    public int StatementId {get;}
    public string Name {get;}
    public string Tags {get;}
    public int ColumnCount {get;}
    public long RowCount {get;private set;}
    internal ResultSetGroup(int statementId,string name,string tags,int columns)
    {StatementId=statementId;Name=name;Tags=tags;ColumnCount=columns;}
    internal void Add(int page,int rows){_pages.Add(page);_starts.Add(RowCount);RowCount+=rows;}

    // Transport chunks can have any number of rows (including zero).
    // Binary search by row offset, not chunk_size or a guessed physical page number.
    public (int PhysicalIndex,int LocalRow) LocateRow(long row)
    {
        if(row<0||row>=RowCount)throw new ArgumentOutOfRangeException(nameof(row));
        int lo=0,hi=_starts.Count;
        while(lo<hi){int mid=lo+(hi-lo)/2;if(_starts[mid]<=row)lo=mid+1;else hi=mid;}
        int index=lo-1;
        return (_pages[index],checked((int)(row-_starts[index])));
    }
}
