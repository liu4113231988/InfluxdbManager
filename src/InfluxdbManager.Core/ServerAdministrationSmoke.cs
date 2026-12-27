using System.Net;
using System.Text;

namespace InfluxdbManager.Core;

internal static class ServerAdministrationSmoke
{
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> run):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>run(request,token);}
    private static HttpResponseMessage Json(string content)=>new(HttpStatusCode.OK){Content=new StringContent(content,Encoding.UTF8,"application/json")};
    internal static async Task VerifyAsync()
    {
        var profile=new ConnectionProfile("test","https://example.invalid/proxy",UserName:"admin");
        const string password="s3cret-'\\-中文";
        var change=new UserChange(UserOperation.Create,"new_user");
        Require(!change.Description.Contains(password)&&!change.ToString()!.Contains(password),"Password in public command.");
        foreach(string name in new[]{"","u;DROP USER admin","u'","u:name","a b"})
        {try{_=new UserChange(UserOperation.Drop,name);throw new Exception("Unsafe user name accepted.");}catch(ArgumentException){}}
        int post=0;
        using(var client=new InfluxHttpClient(profile,"fixture",false,null,new Handler(async(request,token)=>
        {
            Require(request.RequestUri!.AbsolutePath=="/proxy/query","Wrong admin path.");
            if(request.Method==HttpMethod.Get)return Json("""{"results":[{"series":[{"columns":["user","admin"],"values":[["admin",true]]}]}]}""");
            post++;
            string body=Uri.UnescapeDataString((await request.Content!.ReadAsStringAsync(token)).Replace("+"," "));
            Require(request.RequestUri.Query==""&&body=="q="+change.Sql(password),"Password or target routed incorrectly.");
            return Json("""{"results":[{"error":"s3cret-"}]}""");
        })))
        {
            try{await client.ExecuteUserChangeAsync(change,password);throw new Exception("Statement error swallowed.");}
            catch(InfluxClientException ex){Require(ex.Failure==InfluxFailure.ServerError&&!ex.ToString().Contains("s3cret"),"Password error not redacted.");}
            Require(post==1,"Mutation retry.");
        }
        using(var scoped=new InfluxHttpClient(profile with{Database="db"},"fixture",false,null,new Handler((_,_)=>throw new Exception("Scope bypass."))))
        {
            try{await scoped.ListUsersAsync();throw new Exception("Scoped users listed.");}catch(InvalidOperationException){}
            try{await scoped.ListRunningQueriesAsync();throw new Exception("Scoped running queries listed.");}catch(InvalidOperationException){}
        }
        int reads=0,kills=0;
        using(var queryClient=new InfluxHttpClient(profile,"fixture",false,null,new Handler(async(request,token)=>
        {
            if(request.Method==HttpMethod.Post)
            {
                kills++;
                Require(Uri.UnescapeDataString((await request.Content!.ReadAsStringAsync(token)).Replace("+"," "))=="q=KILL QUERY 42","Wrong KILL id.");
                return Json("""{"results":[{"statement_id":0}]}""");
            }
            reads++;
            return Json(reads<3?"""{"results":[{"series":[{"columns":["qid","query","database","duration","host"],"values":[[42,"SELECT value FROM m","db","2s","h"]]}]}]}""":
                """{"results":[{"series":[{"columns":["qid","query","database","duration","host"],"values":[[42,"SELECT changed FROM m","db","2s","h"]]}]}]}""");
        })))
        {
            var selected=(await queryClient.ListRunningQueriesAsync()).Single();
            await queryClient.KillRunningQueryAsync(selected);
            Require(kills==1,"Confirmed KILL not sent.");
            try{await queryClient.KillRunningQueryAsync(selected);throw new Exception("Reused query ID allowed.");}
            catch(InfluxClientException ex){Require(ex.Failure==InfluxFailure.TargetMissing&&kills==1,"Stale KILL sent.");}
            using var other=new InfluxHttpClient(profile,"fixture",false,null,new Handler((_,_)=>throw new Exception("Cross-session KILL sent.")));
            try{await other.KillRunningQueryAsync(selected);throw new Exception("Wrong connection snapshot accepted.");}
            catch(InfluxClientException ex){Require(ex.Failure==InfluxFailure.TargetMissing,"Cross-session KILL not blocked.");}
        }
        using(var hidden=new InfluxHttpClient(profile,"fixture",false,null,new Handler((request,_)=>Task.FromResult(Json(
            request.RequestUri!.Query.Contains("QUERIES")?"""{"results":[{"series":[{"columns":["qid","query","database","duration"],"values":[[1,"CREATE USER x WITH PASSWORD 'secret123'","db",100]]}]}]}""":
            """{"results":[{"series":[{"name":"config","columns":["key","value"],"values":[["password","secret123"],["mode","safe"],["nested",{"password":"nested-secret","count":9223372036854775807,"info":{"key":"token","value":"nested-token"}}]]}]}]}""")))))
        {
            Require(!(await hidden.ListRunningQueriesAsync()).Single().Query.Contains("secret123"),"Running-query secret not redacted.");
            var chunk=(await hidden.ReadSystemReportAsync(ServerReportKind.Diagnostics)).Single();
            var report=chunk.Page;
            Require(report.GetValue(0,1).Value=="[已隐藏]"&&report.GetValue(1,1).Value=="safe","Report redaction wrong.");
            var json=ServerReportJson.Format(chunk);
            Require(!json.Contains("secret123")&&!json.Contains("nested-secret")&&!json.Contains("nested-token")&&json.Contains("9223372036854775807"),"JSON redaction or precision wrong.");
            using var doc=System.Text.Json.JsonDocument.Parse(json);
            Require(doc.RootElement.GetProperty("rows")[2].GetProperty("value").GetProperty("count").GetInt64()==long.MaxValue&&
                doc.RootElement.GetProperty("rows")[2].GetProperty("value").GetProperty("password").GetString()=="[已隐藏]","JSON structure wrong.");

        }
        Require(InfluxHttpClient.DurationMilliseconds("1h2m3.5s")==3723500&&InfluxHttpClient.DurationMilliseconds("123")==123&&
            InfluxHttpClient.DurationMilliseconds("n/a") is null,"Duration parse mismatch.");
    }
    private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
}
