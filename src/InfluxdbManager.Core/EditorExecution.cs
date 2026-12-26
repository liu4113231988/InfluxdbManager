using System.Runtime.CompilerServices;
using System.Diagnostics;
namespace InfluxdbManager.Core;

public static class EditorExecution
{
    /// <summary>Prevalidates the entire document then sequentially executes single read-only GET statements.
    /// MiniInflux does not need to parse multi-statement SQL; both engines see identical isolated requests.</summary>
    public static async IAsyncEnumerable<QueryStreamChunk> ExecuteAsync(InfluxHttpClient client,string database,
        IReadOnlyList<EditorStatement> statements,bool scoped,TimeSpan timeout,[EnumeratorCancellation] CancellationToken token=default)
    {
        if(statements.Count is<1 or>InfluxQlEditor.MaxStatements||timeout<=TimeSpan.Zero||timeout>TimeSpan.FromMinutes(30))
            throw new ArgumentException("Invalid query batch.");
        var queries=statements.Select(s=>s.Query).ToArray();
        foreach(string q in queries)ReadOnlyInfluxQl.Validate(q,scoped);
        var clock=Stopwatch.StartNew();
        for(int i=0;i<queries.Length;i++)
        {
            token.ThrowIfCancellationRequested();var left=timeout-clock.Elapsed;
            if(left<=TimeSpan.Zero)throw new InfluxClientException(InfluxFailure.Timeout,"Total query batch budget expired.");
            int id=i;
            await foreach(var page in client.ExecuteReadOnlyAsync(database,queries[i],left,token).ConfigureAwait(false))
                yield return page with{StatementId=id};
        }
    }
}
