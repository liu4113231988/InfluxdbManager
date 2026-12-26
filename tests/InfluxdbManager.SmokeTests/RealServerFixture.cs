using System.Net.Http.Headers;
using System.Text;
using InfluxdbManager.Core;

internal static class RealServerFixture
{
    internal static async Task VerifyAsync(int port,bool mini,string? readToken=null)
    {
        string url=$"http://127.0.0.1:{port}";
        using var admin=new InfluxHttpClient(new("fixture",url,UserName:"fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        Require((await admin.ListDatabasesAsync()).Contains("allowed_db"),"Missing fixture sentinel.");
        using var reader=mini?new InfluxHttpClient(new("fixture",url,UseToken:true,MiniInflux:true),readToken,true):
            new InfluxHttpClient(new("fixture",url,UserName:"fixture_reader"),"fixture_reader_pw",true);
        if(mini) await VerifyMini(admin,reader,url);
        else await VerifyInflux(admin,reader,url);
        var diagnostics=await admin.ReadSystemReportAsync(ServerReportKind.Diagnostics);
        var stats=await admin.ReadSystemReportAsync(ServerReportKind.Statistics);
        Require(diagnostics.Sum(x=>x.Page.RowCount)>0&&stats.Sum(x=>x.Page.RowCount)>0,"Missing diagnostics/statistics.");
        Require((await admin.ReadStatisticsForAsync("runtime")).Sum(x=>x.Page.RowCount)>0,"Missing runtime statistics.");
        if(mini)Require((await admin.ReadStatisticsForAsync("fixture_measurement","allowed_db")).Sum(x=>x.Page.RowCount)>0,"Missing measurement statistics.");
        var queries=await admin.ListRunningQueriesAsync();
        Console.WriteLine($"PASS: {(mini?"MiniInflux":"InfluxDB")} real server diagnostics {diagnostics.Count} sections, stats {stats.Count}, running-query list {queries.Count}.");
        using var scoped=new InfluxHttpClient(new("fixture",url,"allowed_db","fixture_admin",MiniInflux:mini),"fixture_admin_pw",true);
        try{await scoped.ListRunningQueriesAsync();throw new Exception("Scoped server query enumeration allowed.");}
        catch(InvalidOperationException){}
        await VerifyKillAsync(admin,url,mini);
    }

    private static async Task VerifyInflux(InfluxHttpClient admin,InfluxHttpClient reader,string url)
    {
        string user="manager_client_"+Guid.NewGuid().ToString("N");
        const string password="test-'\\-密碼-123!";
        const string changed="new-'\\-密碼-456!";
        await admin.ExecuteUserChangeAsync(new(UserOperation.Create,user),password);
        try
        {
            Require((await admin.ListUsersAsync()).Any(u=>u.Name==user&&!u.Administrator),"CREATE USER not reflected.");
            await admin.ExecuteUserChangeAsync(new(UserOperation.Grant,user,"allowed_db",DatabasePrivilege.Read));
            Require((await admin.ListGrantsAsync(user)).Any(g=>g.Database=="allowed_db"&&g.Privilege.Equals("READ",StringComparison.OrdinalIgnoreCase)),"GRANT READ missing.");
            using(var created=new InfluxHttpClient(new("fixture",url,"allowed_db",user),password,true))
                Require((await created.ProbeConfiguredDatabaseAsync()).Contains("fixture_measurement"),"Created user authentication failed.");
            await admin.ExecuteUserChangeAsync(new(UserOperation.SetPassword,user),changed);
            using(var created=new InfluxHttpClient(new("fixture",url,"allowed_db",user),changed,true))
                Require((await created.ProbeConfiguredDatabaseAsync()).Contains("fixture_measurement"),"New password failed.");
            using(var old=new InfluxHttpClient(new("fixture",url,"allowed_db",user),password,true))
            {
                try{await old.ProbeConfiguredDatabaseAsync();throw new Exception("Old password remained valid.");}
                catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError){}
            }
            await admin.ExecuteUserChangeAsync(new(UserOperation.Revoke,user,"allowed_db",DatabasePrivilege.Read));
            await admin.ExecuteUserChangeAsync(new(UserOperation.Grant,user,"allowed_db",DatabasePrivilege.Write));
            Require((await admin.ListGrantsAsync(user)).Any(g=>g.Database=="allowed_db"&&g.Privilege.Equals("WRITE",StringComparison.OrdinalIgnoreCase)),"GRANT WRITE missing.");
            using(var restricted=new InfluxHttpClient(new("fixture",url,"allowed_db",user),changed,true))
            {
                try{await restricted.ProbeConfiguredDatabaseAsync();throw new Exception("Write grant read allowed.");}
                catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError){}
            }
            await admin.ExecuteUserChangeAsync(new(UserOperation.Revoke,user,"allowed_db",DatabasePrivilege.Write));
            await admin.ExecuteUserChangeAsync(new(UserOperation.Grant,user,"allowed_db",DatabasePrivilege.All));
            Require((await admin.ListGrantsAsync(user)).Any(g=>g.Database=="allowed_db"&&g.Privilege.Equals("ALL PRIVILEGES",StringComparison.OrdinalIgnoreCase)||g.Database=="allowed_db"&&g.Privilege.Equals("ALL",StringComparison.OrdinalIgnoreCase)),"GRANT ALL missing.");
            await admin.ExecuteUserChangeAsync(new(UserOperation.Revoke,user,"allowed_db",DatabasePrivilege.All));
            Require(!(await admin.ListGrantsAsync(user)).Any(g=>g.Database=="allowed_db"&&!g.Privilege.Equals("NO PRIVILEGES",StringComparison.OrdinalIgnoreCase)),"REVOKE ALL missing.");
            await admin.ExecuteUserChangeAsync(new(UserOperation.GrantAdministrator,user));
            Require((await admin.ListUsersAsync()).Any(u=>u.Name==user&&u.Administrator),"Grant administrator missing.");
            await admin.ExecuteUserChangeAsync(new(UserOperation.RevokeAdministrator,user));
            Require((await admin.ListUsersAsync()).Any(u=>u.Name==user&&!u.Administrator),"Revoke administrator missing.");
            try{await reader.ExecuteUserChangeAsync(new(UserOperation.Drop,user));throw new Exception("Reader dropped user.");}
            catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError){}
            try{await admin.ExecuteUserChangeAsync(new(UserOperation.Drop,"fixture_admin"));throw new Exception("Self-drop allowed.");}
            catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.Unsupported){}
        }
        finally{await admin.ExecuteUserChangeAsync(new(UserOperation.Drop,user));}
        Require(!(await admin.ListUsersAsync()).Any(u=>u.Name==user),"Drop user failed.");
        Console.WriteLine("PASS: InfluxDB user creation, escaped Unicode password/change, read/write/all grant/revoke, administrator grant/revoke, reader deny and self-protection.");
    }

    private static async Task VerifyMini(InfluxHttpClient admin,InfluxHttpClient reader,string url)
    {
        try{await admin.ListUsersAsync();throw new Exception("MiniInflux runtime users allowed.");}
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.Unsupported){}
        string name="manager_token_"+Guid.NewGuid().ToString("N");
        var created=await admin.CreateMiniTokenAsync(name,MiniTokenPermission.Read);
        try
        {
            Require((await admin.ListMiniTokensAsync()).Any(t=>t.Id==created.Info.Id&&t.Permissions=="read"),"Token list missing created item.");
            using var client=new InfluxHttpClient(new("fixture",url,"allowed_db",UseToken:true,MiniInflux:true),created.Secret,true);
            Require((await client.ProbeConfiguredDatabaseAsync()).Contains("fixture_measurement"),"New read token rejected.");
            try{await client.ExecuteManagementAsync(ManagementCommand.DropMeasurement("allowed_db","fixture_measurement"));throw new Exception("Read token mutated data.");}
            catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.ServerError or InfluxFailure.HttpStatus){}
            try{await reader.ListMiniTokensAsync();throw new Exception("Read token inspected admin tokens.");}
            catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.ServerError or InfluxFailure.HttpStatus){}
        }
        finally{await admin.RevokeMiniTokenAsync(created.Info);}
        Require(!(await admin.ListMiniTokensAsync()).Any(t=>t.Id==created.Info.Id),"Token revoke failed.");
        using var revoked=new InfluxHttpClient(new("fixture",url,"allowed_db",UseToken:true,MiniInflux:true),created.Secret,true);
        try{await revoked.ProbeConfiguredDatabaseAsync();throw new Exception("Revoked token still authorized.");}
        catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError){}
        var writeToken=await admin.CreateMiniTokenAsync(name+"_write",MiniTokenPermission.Write);
        try
        {
            using var writeClient=new InfluxHttpClient(new("fixture",url,UseToken:true,MiniInflux:true),writeToken.Secret,true);
            try{await writeClient.ListDatabasesAsync();throw new Exception("Write token read allowed.");}
            catch(InfluxClientException ex) when(ex.Failure is InfluxFailure.HttpStatus or InfluxFailure.ServerError){}
            using var raw=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false});
            raw.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",writeToken.Secret);
            using var response=await raw.PostAsync(url+"/write?db=allowed_db",new StringContent("write_token_fixture value=9i"));
            response.EnsureSuccessStatusCode();
            Require((await admin.ReadMeasurementPreviewAsync("allowed_db","write_token_fixture")).RowCount==1,"Write token could not write.");
            await admin.ExecuteManagementAsync(ManagementCommand.DropMeasurement("allowed_db","write_token_fixture"));
        }
        finally{await admin.RevokeMiniTokenAsync(writeToken.Info);}
        var allToken=await admin.CreateMiniTokenAsync(name+"_all",MiniTokenPermission.All);
        try
        {
            using var allClient=new InfluxHttpClient(new("fixture",url,UseToken:true,MiniInflux:true),allToken.Secret,true);
            Require((await allClient.ListMiniTokensAsync()).Any(t=>t.Id==allToken.Info.Id),"All token cannot manage tokens.");
            try{await allClient.RevokeMiniTokenAsync(allToken.Info);throw new Exception("Current token self revoke allowed.");}
            catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.Unsupported){}
            string temporary="token_fixture_"+Guid.NewGuid().ToString("N");
            await allClient.ExecuteManagementAsync(ManagementCommand.CreateDatabase(temporary));
            await allClient.ExecuteManagementAsync(ManagementCommand.DropDatabase(temporary));
        }
        finally{await admin.RevokeMiniTokenAsync(allToken.Info);}
        Console.WriteLine("PASS: MiniInflux runtime user capability restriction, read/write/all named token create/use/list/revoke, reader deny, revoked token denied.");
    }

    private static async Task VerifyKillAsync(InfluxHttpClient admin,string url,bool mini)
    {
        // A disposable database, bounded data and response, no external systems. The read is deliberately
        // not consumed, applying socket backpressure so SHOW QUERIES can observe the live query.
        string db="kill_fixture_"+Guid.NewGuid().ToString("N");
        await admin.ExecuteManagementAsync(ManagementCommand.CreateDatabase(db));
        try
        {
            using var raw=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(40)};
            raw.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture_admin:fixture_admin_pw")));
            string payload=new('x',1024);
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()*1_000_000;
            for(int batch=0;batch<10;batch++)
            {
                string lines=string.Join("\n",Enumerable.Range(0,1000).Select(i=>$"kill_sample value=\"{payload}\" {now+(batch*1000+i)*1000}"));
                using var write=await raw.PostAsync(url+"/write?db="+db+"&precision=ns",new StringContent(lines));
                write.EnsureSuccessStatusCode();
            }
            string query="SELECT value FROM kill_sample";
            using var request=new HttpRequestMessage(HttpMethod.Get,url+"/query?db="+db+"&chunked=true&chunk_size=100&q="+Uri.EscapeDataString(query));
            using var response=await raw.SendAsync(request,HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            RunningQueryInfo? target=null;
            for(int attempt=0;attempt<10&&target is null;attempt++)
            {
                target=(await admin.ListRunningQueriesAsync()).FirstOrDefault(q=>q.Database==db&&q.Query==query&&q.CanKill);
                if(target is null)await Task.Delay(100);
            }
            if(target is not null)
            {
                try
                {
                    await admin.KillRunningQueryAsync(target);
                    bool gone=false;for(int i=0;i<20&&!gone;i++){gone=!(await admin.ListRunningQueriesAsync()).Any(q=>q.Id==target.Id&&q.Database==db);if(!gone)await Task.Delay(100);}
                    Require(gone,"Killed query remains active.");
                    Console.WriteLine("PASS: "+(mini?"MiniInflux":"InfluxDB")+" real live KILL QUERY and disappearance.");
                }
                catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.TargetMissing)
                {Console.WriteLine("NOTE: live query completed before identity recheck; stale KILL refused.");}
            }
            else Console.WriteLine("NOTE: live query completed before observation; KILL identity tested in protocol smoke.");
        }
        finally{await admin.ExecuteManagementAsync(ManagementCommand.DropDatabase(db));}
    }
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
