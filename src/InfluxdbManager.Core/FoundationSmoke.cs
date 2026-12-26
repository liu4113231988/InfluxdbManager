namespace InfluxdbManager.Core;

public static class FoundationSmoke
{
    public static void Verify()
    {
        InfluxHttpSmoke.VerifyAsync().GetAwaiter().GetResult();
        ManagementSmoke.VerifyAsync().GetAwaiter().GetResult();
        AdvancedManagementSmoke.Verify();
        ServerAdministrationSmoke.VerifyAsync().GetAwaiter().GetResult();
        WriteAndConfigSmoke.VerifyAsync().GetAwaiter().GetResult();
        EditorAndResultSmoke.VerifyAsync().GetAwaiter().GetResult();
        QueryStreamSmoke.VerifyAsync().GetAwaiter().GetResult();
        QueryExportSmoke.VerifyAsync().GetAwaiter().GetResult();
        ConnectionStoreSmoke.Verify();
        var c=new QueryStreamChunk(0,"INDEX",[new("site","a"),new("device","1")],true,
            new QueryResultPage(["time","value"],[[new(ResultValueKind.String,"t"),new(ResultValueKind.Number,"1")]]));
        var other=c with{Tags=[new("site","b")]};
        var index=ResultSetIndex.From([c,other,c with{Tags=[new("device","1"),new("site","a")],Partial=false},c with{StatementId=1},
            c with{Page=new QueryResultPage(["value","time"],[])}]);
        if(index.Groups[0].LocateRow(1)!=(2,0))throw new Exception("Logical row locator lost interleaved page.");
        var empty=c with{Page=new QueryResultPage(c.Page.Columns,[])};
        var zero=ResultSetIndex.From([empty,c,empty,c,empty]);
        if(zero.Groups[0].LocateRow(0)!=(1,0)||zero.Groups[0].LocateRow(1)!=(3,0))
            throw new Exception("Logical row locator did not skip zero-row chunks.");
        if(index.Groups.Count!=4||index.Groups[0].RowCount!=2||!index.Groups[0].Pages.SequenceEqual(new[]{0,2})||
           index.Page(2)!=new ResultSetPage(0,1,1)||index.RowCount!=4)throw new Exception("Logical result grouping lost identity/order.");
        var profile = new ConnectionProfile("测试", "https://localhost:8086/", "metrics", "reader");
        if (ConnectionProfile.Deserialize(ConnectionProfile.Serialize(profile)) != profile ||
            profile.ValidateEndpoint().Port != 8086)
            throw new InvalidOperationException("Profile JSON or endpoint roundtrip failed.");

        foreach (var address in new[] { "file:///tmp/test", "ftp://localhost", "https://u:p@localhost", "https://localhost?p=secret", "https://localhost/#secret" })
        {
            try { (profile with { Address = address }).ValidateEndpoint(); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("Unsafe endpoint accepted.");
        }
    }
}
