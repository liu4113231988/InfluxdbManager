namespace InfluxdbManager.Core;

public sealed partial class InfluxHttpClient
{
    public async Task<LineWriteResult> WriteLineProtocolAsync(string database,string policy,PreparedLineProtocol prepared,
        int batchPoints=1000,int timeoutSeconds=60,Action<LineWriteResult>? progress=null,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(prepared);ValidateDatabase(database);_=QuoteIdentifier(policy);
        if(batchPoints is <1 or >5000||timeoutSeconds is <5 or >120)throw new ArgumentException("Write batch or timeout out of range.");
        int accepted=0,batches=0,uncertain=0;
        try
        {
            // MiniInflux may implicitly create a missing DB/RP on write. Require read-back evidence first.
            var policies=await ListRetentionPoliciesAsync(database,token).ConfigureAwait(false);
            // MiniInflux v0.11 strips literal backslashes when unescaping strings/identifiers.
            // Fail closed before any POST, including a mislabeled connection lacking InfluxDB RP metadata.
            if(prepared.HasLiteralBackslash&&(_miniInflux||!policies.Columns.Contains("shardGroupDuration",StringComparer.Ordinal)))
                return new(0,0,0,"当前后端无法保证保留字面反斜杠（MiniInflux 0.11.0 已知限制）；为避免数据改变，未发送写入。");
            int name=Array.IndexOf(policies.Columns.ToArray(),"name");
            if(name<0||!Enumerable.Range(0,policies.RowCount).Any(r=>policies.GetValue(r,name).Value==policy))
                return new(0,0,0,"目标保留策略不存在或无法验证。");
            string path="write?db="+Uri.EscapeDataString(database)+"&rp="+Uri.EscapeDataString(policy)+"&precision="+LineProtocol.Precision(prepared.Precision);
            await foreach(var batch in prepared.Batches(batchPoints,token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();uncertain=batch.Points;
                using var content=new ByteArrayContent(batch.Data);content.Headers.ContentType=new("text/plain"){CharSet="utf-8"};
                await SendAsync(path,(response,_,ct)=>
                {
                    ct.ThrowIfCancellationRequested();
                    if(response.StatusCode!=System.Net.HttpStatusCode.NoContent)throw new InfluxClientException(InfluxFailure.InvalidResponse,"Expected HTTP 204.");
                    return Task.FromResult(true);
                },token,content,TimeSpan.FromSeconds(timeoutSeconds)).ConfigureAwait(false);
                accepted+=batch.Points;batches++;uncertain=0;
                progress?.Invoke(new(accepted,batches,0,null));
            }
            if(accepted!=prepared.Points)return new(accepted,batches,0,"预览与实际读取数量不一致。");
            return new(accepted,batches,0,null);
        }
        catch(OperationCanceledException){return new(accepted,batches,uncertain,"已请求取消。");}
        catch(InfluxClientException ex){return new(accepted,batches,uncertain,"服务器响应失败："+ex.Failure+(ex.StatusCode is{} code?$" HTTP {(int)code}":""));}
        catch{return new(accepted,batches,uncertain,"文件或网络异常。");}
    }
}
