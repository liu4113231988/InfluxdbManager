namespace InfluxdbManager.Core;

public sealed partial class InfluxHttpClient
{
    // One transient read-only UI directory, not a per-tab cache. The bound
    // protects layout extent (28 DIP/row), string memory and backend scan time.
    public const int FullDirectoryLimit=300_000;
    public sealed record FullDirectory(IReadOnlyList<string> Items,bool HasMore);
    public Task<FullDirectory> ReadMeasurementSeriesAsync(string database,string measurement,CancellationToken token=default)
        => ReadDirectoryAsync(database,"SHOW SERIES FROM "+QuoteIdentifier(measurement),"key",null,5000,token);
    public Task<FullDirectory> ReadTagKeysAsync(string database,string measurement,CancellationToken token=default)
        => ReadDirectoryAsync(database,"SHOW TAG KEYS FROM "+QuoteIdentifier(measurement),"tagKey",null,200,token);
    public Task<FullDirectory> ReadTagValuesAsync(string database,string measurement,string tag,CancellationToken token=default)
        => ReadDirectoryAsync(database,"SHOW TAG VALUES FROM "+QuoteIdentifier(measurement)+" WITH KEY = "+QuoteIdentifier(tag),"value",tag,200,token);

    private async Task<FullDirectory> ReadDirectoryAsync(string db,string command,string column,string? tag,int batchSize,CancellationToken token)
    {
        ValidateDatabase(db);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        var items=new List<string>();var seen=new HashSet<string>(StringComparer.Ordinal);
        long chars=0;const long charLimit=32L*1024*1024;
        while(true)
        {
            int offset=items.Count;
            int limit=Math.Min(batchSize,FullDirectoryLimit-offset+1); // probe one extra row to distinguish exact cap
            string sql=command+" LIMIT "+limit.ToString(System.Globalization.CultureInfo.InvariantCulture)+
                (offset==0?"":" OFFSET "+offset.ToString(System.Globalization.CultureInfo.InvariantCulture));
            IReadOnlyList<QueryStreamChunk> chunks;
            try{chunks=await ReadMetadataChunksAsync(db,sql,budget.Token).ConfigureAwait(false);}
            catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.ResponseTooLarge&&limit>1)
            {batchSize=Math.Max(1,limit/2);continue;}
            int count=0;
            foreach(var chunk in chunks)
            {
                var page=chunk.Page;
                if(chunk.StatementId!=0||chunk.Partial||chunk.Tags.Count!=0)throw Invalid();
                if(page.RowCount==0)continue;
                if(tag is null?(page.Columns.Count!=1||page.Columns[0]!=column):
                    (page.Columns.Count!=2||page.Columns[0]!="key"||page.Columns[1]!="value"))throw Invalid();
                for(int row=0;row<page.RowCount;row++)
                {
                    budget.Token.ThrowIfCancellationRequested();
                    var value=page.GetValue(row,tag is null?0:1);
                    if(++count>limit||value.Kind!=ResultValueKind.String||value.Value is not{} item||tag is null&&item.Length==0||
                        tag is not null&&(page.GetValue(row,0).Kind!=ResultValueKind.String||page.GetValue(row,0).Value!=tag)||
                        !seen.Add(item))throw Invalid();
                    if(items.Count==FullDirectoryLimit||chars+item.Length>charLimit)
                        return new(items.AsReadOnly(),true);
                    chars+=item.Length;items.Add(item);
                }
            }
            if(count<limit)return new(items.AsReadOnly(),false);
        }
    }
}
