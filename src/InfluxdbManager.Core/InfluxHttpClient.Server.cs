using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InfluxdbManager.Core;

public sealed partial class InfluxHttpClient
{
    private readonly Guid _serverSession=Guid.NewGuid();
    private void RequireUnrestricted()
    {
        if(_database is not null)throw new InvalidOperationException("Server administration requires an unrestricted connection.");
    }
    private void RequireInfluxUsers()
    {
        RequireUnrestricted();
        if(_miniInflux)throw new InfluxClientException(InfluxFailure.Unsupported,"MiniInflux does not support runtime InfluxDB users and grants.");
    }
    private void RequireMiniTokens()
    {
        RequireUnrestricted();
        if(!_miniInflux)throw new InfluxClientException(InfluxFailure.Unsupported,"Named tokens require explicit MiniInflux backend selection.");
    }
    private static string RequiredString(QueryResultPage page,int row,string column)
    {
        int i=Array.IndexOf(page.Columns.ToArray(),column);
        if(i<0||page.GetValue(row,i).Kind!=ResultValueKind.String||page.GetValue(row,i).Value is not{} text)throw Invalid();
        return text;
    }
    private static string OptionalText(QueryResultPage page,int row,string column)
    {
        int i=Array.IndexOf(page.Columns.ToArray(),column);
        return i<0?"":page.GetValue(row,i).Value??"";
    }

    public async Task<IReadOnlyList<InfluxUser>> ListUsersAsync(CancellationToken token=default)
    {
        RequireInfluxUsers();
        var chunks=await ReadMetadataChunksAsync(null,"SHOW USERS",token).ConfigureAwait(false);
        var list=new List<InfluxUser>();var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var chunk in chunks)
        {
            var p=chunk.Page;
            for(int r=0;r<p.RowCount;r++)
            {
                string name=RequiredString(p,r,"user");
                int col=Array.IndexOf(p.Columns.ToArray(),"admin");
                if(string.IsNullOrEmpty(name)||col<0||p.GetValue(r,col).Kind!=ResultValueKind.Boolean||
                    !bool.TryParse(p.GetValue(r,col).Value,out bool admin)||!names.Add(name))throw Invalid();
                if(list.Count>=1000)throw TooLarge();
                list.Add(new(name,admin));
            }
        }
        return list.AsReadOnly();
    }

    public async Task<IReadOnlyList<InfluxGrant>> ListGrantsAsync(string user,CancellationToken token=default)
    {
        RequireInfluxUsers(); SeriesTagEquals.SafeAtom(user);
        var chunks=await ReadMetadataChunksAsync(null,"SHOW GRANTS FOR "+QuoteIdentifier(user),token).ConfigureAwait(false);
        var result=new List<InfluxGrant>();var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var part in chunks)
        for(int r=0;r<part.Page.RowCount;r++)
        {
            string db=RequiredString(part.Page,r,"database"), privilege=RequiredString(part.Page,r,"privilege");
            if(string.IsNullOrEmpty(db)||!names.Add(db)||result.Count>=1000)throw Invalid();
            result.Add(new(db,privilege));
        }
        return result.AsReadOnly();
    }

    public async Task ExecuteUserChangeAsync(UserChange change,string? password=null,CancellationToken token=default)
    {
        RequireInfluxUsers();ArgumentNullException.ThrowIfNull(change);
        string sql=change.Sql(password); // not stored on command or exposed in status/logs
        var users=await ListUsersAsync(token).ConfigureAwait(false);
        var found=users.FirstOrDefault(u=>u.Name==change.User);
        if(change.Operation==UserOperation.Create ? found is not null : found is null)
            throw new InfluxClientException(change.Operation==UserOperation.Create?InfluxFailure.TargetExists:InfluxFailure.TargetMissing,"User state changed.");
        if(change.Operation is UserOperation.Drop or UserOperation.RevokeAdministrator)
        {
            if(change.User==_currentUser || found?.Administrator==true && users.Count(u=>u.Administrator)<=1)
                throw new InfluxClientException(InfluxFailure.Unsupported,"Cannot remove the current or last administrator.");
        }
        if(change.Database is{} db && !(await ListDatabasesAsync(token).ConfigureAwait(false)).Contains(db,StringComparer.Ordinal))
            throw new InfluxClientException(InfluxFailure.TargetMissing,"Grant target database does not exist.");
        using var form=new FormUrlEncodedContent([new KeyValuePair<string,string>("q",sql)]);
        await SendAsync("query",ParseMutationAsync,token,form).ConfigureAwait(false);
    }

    private static JsonElement Property(JsonElement obj,string name)
    {
        if(obj.ValueKind!=JsonValueKind.Object)throw Invalid();
        JsonElement found=default;bool seen=false;
        foreach(var x in obj.EnumerateObject())
        if(x.Name.Equals(name,StringComparison.OrdinalIgnoreCase))
        {
            if(seen)throw Invalid();seen=true;found=x.Value;
        }
        return found;
    }
    private static string JsonString(JsonElement obj,string key,bool optional=false)
    {
        var value=Property(obj,key);
        if(optional&&value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return "";
        if(value.ValueKind!=JsonValueKind.String||value.GetString() is not{} text||text.Length>4096||text.Any(char.IsControl))throw Invalid();
        return text;
    }
    private static MiniTokenInfo TokenInfo(JsonElement obj)
    {
        var created=Property(obj,"createdAtNs");
        string? stamp=created.ValueKind is JsonValueKind.String?created.GetString():
            created.ValueKind==JsonValueKind.Number?created.GetRawText():null;
        string id=JsonString(obj,"id"),name=JsonString(obj,"name"),prefix=JsonString(obj,"prefix"),permissions=JsonString(obj,"permissions");
        if(string.IsNullOrEmpty(id)||string.IsNullOrEmpty(name)||string.IsNullOrEmpty(prefix)||
            permissions is not ("read" or "write" or "all"))throw Invalid();
        return new(id,name,prefix,permissions,stamp);
    }
    private static async Task<JsonDocument> ReadAdminJsonAsync(HttpResponseMessage response,CancellationToken token)
    {
        if(response.Content.Headers.ContentLength>MetadataLimit)throw TooLarge();
        await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory=new MemoryStream();
        var buffer=new byte[8192];
        while(true){int n=await stream.ReadAsync(buffer,token).ConfigureAwait(false);if(n==0)break;if(memory.Length+n>MetadataLimit)throw TooLarge();memory.Write(buffer,0,n);}
        try{return JsonDocument.Parse(memory.GetBuffer().AsMemory(0,(int)memory.Length));}
        catch(JsonException){throw Invalid();}
    }
    private static void CheckAdminError(JsonElement obj)
    {
        if(obj.ValueKind==JsonValueKind.Object && Property(obj,"error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            throw new InfluxClientException(InfluxFailure.ServerError,"MiniInflux reported an administration error.");
    }
    public Task<IReadOnlyList<MiniTokenInfo>> ListMiniTokensAsync(CancellationToken token=default)
    {
        RequireMiniTokens();
        return SendAsync("admin/api/tokens",async(response,_,ct)=>
        {
            using var json=await ReadAdminJsonAsync(response,ct).ConfigureAwait(false);
            var root=json.RootElement;CheckAdminError(root);
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()>1000)throw Invalid();
            var list=new List<MiniTokenInfo>();var ids=new HashSet<string>(StringComparer.Ordinal);
            foreach(var element in root.EnumerateArray())
            {
                var info=TokenInfo(element);if(!ids.Add(info.Id))throw Invalid();list.Add(info);
            }
            return (IReadOnlyList<MiniTokenInfo>)list.AsReadOnly();
        },token);
    }
    public async Task<CreatedMiniToken> CreateMiniTokenAsync(string name,MiniTokenPermission permission,CancellationToken token=default)
    {
        RequireMiniTokens();SeriesTagEquals.SafeAtom(name);
        if(!Enum.IsDefined(permission))throw new ArgumentException("Invalid token permission.");
        if((await ListMiniTokensAsync(token).ConfigureAwait(false)).Any(t=>t.Name==name))
            throw new InfluxClientException(InfluxFailure.TargetExists,"Token name already exists.");
        using var memory=new MemoryStream();
        using(var writer=new Utf8JsonWriter(memory))
        {writer.WriteStartObject();writer.WriteString("name",name);writer.WriteString("permissions",permission.ToString().ToLowerInvariant());writer.WriteEndObject();}
        using var content=new ByteArrayContent(memory.ToArray());content.Headers.ContentType=new("application/json");
        return await SendAsync("admin/api/tokens",async(response,_,ct)=>
        {
            using var json=await ReadAdminJsonAsync(response,ct).ConfigureAwait(false);
            var root=json.RootElement;CheckAdminError(root);
            var info=TokenInfo(root);string secret=JsonString(root,"token");
            if(info.Name!=name||info.Permissions!=permission.ToString().ToLowerInvariant()||string.IsNullOrWhiteSpace(secret))throw Invalid();
            return new CreatedMiniToken(info,secret);
        },token,content).ConfigureAwait(false);
    }
    public async Task RevokeMiniTokenAsync(MiniTokenInfo target,CancellationToken token=default)
    {
        RequireMiniTokens();ArgumentNullException.ThrowIfNull(target);SeriesTagEquals.SafeAtom(target.Id);
        var actual=(await ListMiniTokensAsync(token).ConfigureAwait(false)).FirstOrDefault(t=>t.Id==target.Id);
        if(actual!=target)throw new InfluxClientException(InfluxFailure.TargetMissing,"Token changed.");
        if(_authorization?.Scheme=="Bearer"&&_authorization.Parameter?.StartsWith(target.Prefix,StringComparison.Ordinal)==true)
            throw new InfluxClientException(InfluxFailure.Unsupported,"Cannot revoke the current session token.");
        await SendAsync("admin/api/tokens/"+Uri.EscapeDataString(target.Id),async(response,_,ct)=>
        {
            using var json=await ReadAdminJsonAsync(response,ct).ConfigureAwait(false);CheckAdminError(json.RootElement);
            if(json.RootElement.ValueKind!=JsonValueKind.Object)throw Invalid();
            return true;
        },token,method:HttpMethod.Delete).ConfigureAwait(false);
    }

    private static bool Sensitive(string label)=>new[]{"password","secret","token","authorization","credential","private_key","private-key","api_key","api-key","access-key","passphrase"}.Any(x=>label.Contains(x,StringComparison.OrdinalIgnoreCase));
    public Task<IReadOnlyList<QueryStreamChunk>> ReadSystemReportAsync(ServerReportKind report,CancellationToken token=default)
    {
        RequireUnrestricted();
        string query=report switch{ServerReportKind.Diagnostics=>"SHOW DIAGNOSTICS",ServerReportKind.Statistics=>"SHOW STATS",_=>throw new ArgumentException("Invalid report.")};
        return ReadServerReportAsync(null,query,token);
    }
    public Task<IReadOnlyList<QueryStreamChunk>> ReadStatisticsForAsync(string module,string? database=null,CancellationToken token=default)
    {
        RequireUnrestricted();SeriesTagEquals.SafeAtom(module);
        if(database is not null)
        {
            if(!_miniInflux)throw new ArgumentException("Database-scoped module statistics requires MiniInflux preset.");
            ValidateDatabase(database);
        }
        return ReadServerReportAsync(database,"SHOW STATS FOR '"+module+"'",token);
    }
    private async Task<IReadOnlyList<QueryStreamChunk>> ReadServerReportAsync(string? database,string query,CancellationToken token)
    {
        var chunks=await ReadMetadataChunksAsync(database,query,token).ConfigureAwait(false);
        return chunks.Select(c=>
        {
            var p=c.Page;int key=Array.IndexOf(p.Columns.ToArray(),"key");var rows=new List<IReadOnlyList<ResultValue>>();
            for(int r=0;r<p.RowCount;r++)
            {
                bool sensitiveKey=key>=0&&Sensitive(p.GetValue(r,key).Value??"");
                rows.Add(p.Columns.Select((name,col)=>Sensitive(name)||(sensitiveKey&&col!=key)?
                    new ResultValue(ResultValueKind.String,"[已隐藏]"):RedactStructuredReportValue(p.GetValue(r,col))).ToArray());
            }
            return c with{Page=new QueryResultPage(p.Columns,rows),Tags=c.Tags.Select(t=>new KeyValuePair<string,string>(t.Key,Sensitive(t.Key)?"[已隐藏]":t.Value)).ToArray()};
        }).ToArray();
    }
    // JSON-valued diagnostic cells can themselves contain named credentials.
    // Sanitize nested objects before either property view or JSON copy.
    private static ResultValue RedactStructuredReportValue(ResultValue value)
    {
        if(value.Kind!=ResultValueKind.Json||value.Value is not{} json)return value;
        using var parsed=JsonDocument.Parse(json);
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer,QueryChunkCodec.WriterOptions))
            RedactElement(writer,parsed.RootElement);
        return new(ResultValueKind.Json,Encoding.UTF8.GetString(buffer.ToArray()));
    }
    private static void RedactElement(Utf8JsonWriter writer,JsonElement element)
    {
        if(element.ValueKind==JsonValueKind.Object)
        {
            bool sensitiveKey=element.EnumerateObject().Any(p=>p.Name.Equals("key",StringComparison.OrdinalIgnoreCase)&&
                p.Value.ValueKind==JsonValueKind.String&&Sensitive(p.Value.GetString()??""));
            writer.WriteStartObject();
            foreach(var property in element.EnumerateObject())
            {
                writer.WritePropertyName(property.Name);
                if(Sensitive(property.Name)||(sensitiveKey&&!property.Name.Equals("key",StringComparison.OrdinalIgnoreCase)))writer.WriteStringValue("[已隐藏]");
                else RedactElement(writer,property.Value);
            }
            writer.WriteEndObject();
        }
        else if(element.ValueKind==JsonValueKind.Array)
        {
            writer.WriteStartArray();foreach(var item in element.EnumerateArray())RedactElement(writer,item);writer.WriteEndArray();
        }
        else element.WriteTo(writer);
    }
    private static string RedactQuery(string query)=>Sensitive(query)?"[包含可能的认证信息，已隐藏查询文本]":query;
    public async Task<IReadOnlyList<RunningQueryInfo>> ListRunningQueriesAsync(CancellationToken token=default)
    {
        RequireUnrestricted();
        var chunks=await ReadMetadataChunksAsync(null,"SHOW QUERIES",token).ConfigureAwait(false);
        var list=new List<RunningQueryInfo>();var seen=new HashSet<long>();var observed=DateTimeOffset.UtcNow;
        foreach(var part in chunks)
        for(int r=0;r<part.Page.RowCount;r++)
        {
            var p=part.Page;
            if(!long.TryParse(OptionalText(p,r,"qid"),NumberStyles.None,CultureInfo.InvariantCulture,out long id)||id<=0||
                !seen.Add(id)||list.Count>=1000)throw Invalid();
            string query=RequiredString(p,r,"query"),db=OptionalText(p,r,"database"),host=OptionalText(p,r,"host"),duration=OptionalText(p,r,"duration");
            var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(query+"\0"+db+"\0"+host)));
            list.Add(new(_serverSession,id,RedactQuery(query),db,host,duration,OptionalText(p,r,"status"),DurationMilliseconds(duration),fingerprint,observed));
        }
        return list.AsReadOnly();
    }
    internal static double? DurationMilliseconds(string value)
    {
        if(double.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out double number)&&number>=0&&double.IsFinite(number))return number;
        double total=0;int i=0;
        while(i<value.Length)
        {
            int start=i;while(i<value.Length&&(char.IsAsciiDigit(value[i])||value[i]=='.'))i++;
            if(start==i||!double.TryParse(value.AsSpan(start,i-start),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double amount))return null;
            start=i;while(i<value.Length&&(char.IsLetter(value[i])||value[i]=='µ'))i++;
            double factor=value[start..i] switch{"h"=>3600000,"m"=>60000,"s"=>1000,"ms"=>1,"us" or "µs"=>0.001,"ns"=>0.000001,_=>-1};
            if(factor<0||amount<0)return null;total+=amount*factor;
        }
        return value.Length>0&&double.IsFinite(total)?total:null;
    }
    public async Task KillRunningQueryAsync(RunningQueryInfo target,CancellationToken token=default)
    {
        RequireUnrestricted();ArgumentNullException.ThrowIfNull(target);
        if(target.Owner!=_serverSession||!target.CanKill||(DateTimeOffset.UtcNow-target.Observed).TotalSeconds>30)
            throw new InfluxClientException(InfluxFailure.TargetMissing,"Refresh the selected running query.");
        var fresh=(await ListRunningQueriesAsync(token).ConfigureAwait(false)).FirstOrDefault(q=>q.Id==target.Id);
        if(fresh is null||fresh.Fingerprint!=target.Fingerprint||!fresh.CanKill||fresh.Milliseconds!.Value<target.Milliseconds!.Value||
            Math.Abs((fresh.Milliseconds.Value-target.Milliseconds.Value)-(fresh.Observed-target.Observed).TotalMilliseconds)>5000)
            throw new InfluxClientException(InfluxFailure.TargetMissing,"Query disappeared or changed.");
        using var form=new FormUrlEncodedContent([new KeyValuePair<string,string>("q","KILL QUERY "+target.Id.ToString(CultureInfo.InvariantCulture))]);
        await SendAsync("query",ParseMutationAsync,token,form).ConfigureAwait(false);
    }
}
