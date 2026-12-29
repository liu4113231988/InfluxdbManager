using System.Globalization;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;
using CheckBoxCtl=AwAUI.Controls.CheckBox;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private enum ServerMutation { User,CreateToken,RevokeToken,Kill }
    private sealed record ServerDraft(string Name="",string Db="",DatabasePrivilege Privilege=DatabasePrivilege.Read,
        bool Admin=false,MiniTokenPermission TokenPermission=MiniTokenPermission.Read);
    private sealed record ServerPending(WorkspaceSession Session,ServerMutation Kind,string Target,string Description,
        UserChange? User=null,MiniTokenInfo? Token=null,MiniTokenPermission TokenPermission=MiniTokenPermission.Read,RunningQueryInfo? Query=null);
    private readonly State<bool> _serverMode=new(false);
    private enum ServerFocus { Accounts,Diagnostics,Statistics,Running }
    private readonly State<ServerFocus> _serverFocus=new(ServerFocus.Accounts);
    private readonly State<ServerDraft> _serverDraft=new(new());
    private readonly State<ServerPending?> _pendingServer=new((ServerPending?)null);
    private readonly State<string> _serverConfirm=new("");
    private readonly State<string> _serverPassword=new("");
    private readonly State<string> _serverPasswordRepeat=new("");
    private readonly State<IReadOnlyList<InfluxUser>> _serverUsers=new(Array.Empty<InfluxUser>());
    private readonly State<IReadOnlyList<InfluxGrant>> _serverGrants=new(Array.Empty<InfluxGrant>());
    private readonly State<IReadOnlyList<MiniTokenInfo>> _serverTokens=new(Array.Empty<MiniTokenInfo>());
    private readonly State<MiniTokenInfo?> _selectedToken=new((MiniTokenInfo?)null);
    private readonly State<CreatedMiniToken?> _newToken=new((CreatedMiniToken?)null);
    private readonly State<bool> _showNewToken=new(false);
    private readonly State<string> _serverFilter=new("");
    private readonly State<IReadOnlyList<QueryStreamChunk>> _serverReport=new(Array.Empty<QueryStreamChunk>());
    private readonly State<int> _reportIndex=new(0),_reportRow=new(0);
    private readonly State<bool> _reportJson=new(false);
    private readonly ScrollController _reportScroll=DialogController();
    private readonly State<IReadOnlyList<RunningQueryInfo>> _runningQueries=new(Array.Empty<RunningQueryInfo>());
    private readonly State<RunningQueryInfo?> _selectedRunning=new((RunningQueryInfo?)null);
    private readonly State<string> _runningFilter=new("");
    private readonly State<string> _statsModule=new("runtime");

    private void ClearServerConfirmation()
    {
        _pendingServer.Value=null;_serverConfirm.Value="";_serverPassword.Value="";_serverPasswordRepeat.Value="";
    }
    private void ResetServer()
    {
        ClearServerConfirmation();_serverDraft.Value=new();_serverUsers.Value=[];_serverGrants.Value=[];_serverTokens.Value=[];
        _selectedToken.Value=null;_newToken.Value=null;_showNewToken.Value=false;_serverFilter.Value="";_reportJson.Value=false;_dialogAccountScroll.JumpTo(0,0);_serverFocus.Value=ServerFocus.Accounts;_statsModule.Value="runtime";
        _serverReport.Value=[];_reportIndex.Value=_reportRow.Value=0;_reportScroll.JumpTo(0,0);_runningQueries.Value=[];_selectedRunning.Value=null;_runningFilter.Value="";
    }
    private void EditServer(Func<ServerDraft,ServerDraft> edit)
    {
        if(_busy.Value)return;var previous=_serverDraft.Value;var next=edit(previous);
        if(next.Name!=previous.Name)_serverGrants.Value=[];
        _serverDraft.Value=next;ClearServerConfirmation();
    }
    private void OpenServerAccounts()=>OpenServerTool(ServerFocus.Accounts);

    private void OpenServerTool(ServerFocus focus)
    {
        if(_busy.Value||_mutating.Value||_active.Value is not{Profile.Database:null})return;
        OpenManagement();
        _serverMode.Value=true;_serverFocus.Value=focus;
        switch(focus)
        {
            case ServerFocus.Accounts:LoadServerAccounts();break;
            case ServerFocus.Diagnostics:LoadReport(ServerReportKind.Diagnostics);break;
            case ServerFocus.Statistics:LoadReport(ServerReportKind.Statistics);break;
            case ServerFocus.Running:LoadRunning();break;
        }
    }
    private string ServerDialogTitle(WorkspaceSession session)=>_serverFocus.Value switch
    {
        ServerFocus.Diagnostics=>"服务器诊断",
        ServerFocus.Statistics=>"服务器统计",
        ServerFocus.Running=>"运行查询",
        _=>session.Profile.MiniInflux?"命名 Token 管理":"用户与权限管理"
    };

    private void LoadServerAccounts()
    {
        if(_busy.Value||_active.Value is not{} s||s.Profile.Database is not null)return;
        _serverGrants.Value=[];_selectedToken.Value=null;
        bool mini=s.Profile.MiniInflux;
        BeginAdvancedLoad(async(client,token)=>
        {
            if(mini){var tokens=await client.ListMiniTokensAsync(token).ConfigureAwait(false);
                return ()=>{_serverTokens.Value=tokens;_status.Value=$"命名 Token：{tokens.Count} 项。";};}
            var users=await client.ListUsersAsync(token).ConfigureAwait(false);
            return ()=>{_serverUsers.Value=users;_status.Value=$"用户：{users.Count} 项。";};
        });
    }
    private void LoadServerGrants()
    {
        if(_busy.Value||!_serverUsers.Value.Any(u=>u.Name==_serverDraft.Value.Name))return;
        string name=_serverDraft.Value.Name;_serverGrants.Value=[];
        BeginAdvancedLoad(async(client,token)=>
        {
            var grants=await client.ListGrantsAsync(name,token).ConfigureAwait(false);
            return ()=>{if(_serverDraft.Value.Name==name){_serverGrants.Value=grants;_status.Value=$"{name} 的数据库权限：{grants.Count} 项。";}};
        });
    }
    private void PrepareUser(UserOperation operation)
    {
        if(_busy.Value||_active.Value is not{} s||s.Profile.Database is not null||s.Profile.MiniInflux)return;
        try
        {
            var d=_serverDraft.Value;
            var change=new UserChange(operation,d.Name,operation is UserOperation.Grant or UserOperation.Revoke?d.Db:null,d.Privilege,d.Admin);
            if(operation!=UserOperation.Create&&!_serverUsers.Value.Any(u=>u.Name==change.User))throw new ArgumentException("Select existing user.");
            PrepareServer(new(s,ServerMutation.User,change.User,change.Description,User:change));
        }
        catch(ArgumentException){_status.Value="请核对用户名称、所选数据库与权限，已有用户须从列表选择。";}
    }
    private void PrepareServer(ServerPending pending)
    {
        if(_busy.Value||!ReferenceEquals(_active.Value,pending.Session)||pending.Session.Profile.Database is not null)return;
        ClearServerConfirmation();_managementDialogScroll.JumpTo(0,0);_pendingServer.Value=pending;
        _status.Value=IsServerDeletion(pending)?"请在弹窗中核对连接及删除目标。":"请核对连接及目标，输入完整目标名称确认。";
    }
    private void PrepareTokenCreate()
    {
        if(_busy.Value||_active.Value is not{} s||!s.Profile.MiniInflux||s.Profile.Database is not null)return;
        var d=_serverDraft.Value;
        if(_newToken.Value is not null){_status.Value="请先复制或明确清除上次创建的 Token。";return;}
        PrepareServer(new(s,ServerMutation.CreateToken,d.Name,$"创建命名 Token {d.Name}（{d.TokenPermission}）",TokenPermission:d.TokenPermission));
    }
    private void ConfirmServer(ServerPending p)
    {
        if(_busy.Value||!ReferenceEquals(_pendingServer.Value,p)||!ReferenceEquals(_active.Value,p.Session)||
            (!IsServerDeletion(p)&&_serverConfirm.Value!=p.Target)||string.IsNullOrWhiteSpace(p.Target))return;
        string? password=p.User?.NeedsPassword==true?_serverPassword.Value:null;
        if(p.User?.NeedsPassword==true&&(string.IsNullOrEmpty(password)||password!=_serverPasswordRepeat.Value))return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        InvalidateRequest();_busy.Value=true;_mutating.Value=true;
        var source=new CancellationTokenSource();_request=source;
        _status.Value="正在执行服务器命令，等待实际响应；不要关闭或切换。";
        _=ExecuteServerAsync(p,password,source,_generation,dispatcher);
    }
    private async Task ExecuteServerAsync(ServerPending p,string? password,CancellationTokenSource source,long generation,IDispatcher dispatcher)
    {
        string status;bool failed=false;bool acknowledged=false;CreatedMiniToken? created=null;IReadOnlyList<InfluxUser>? users=null;IReadOnlyList<MiniTokenInfo>? tokens=null;
        IReadOnlyList<InfluxGrant>? grants=null;IReadOnlyList<RunningQueryInfo>? queries=null;
        try
        {
            var client=p.Session.Client;
            switch(p.Kind)
            {
                case ServerMutation.User:await client.ExecuteUserChangeAsync(p.User!,password,source.Token).ConfigureAwait(false);break;
                case ServerMutation.CreateToken:created=await client.CreateMiniTokenAsync(p.Target,p.TokenPermission,source.Token).ConfigureAwait(false);break;
                case ServerMutation.RevokeToken:await client.RevokeMiniTokenAsync(p.Token!,source.Token).ConfigureAwait(false);break;
                case ServerMutation.Kill:await client.KillRunningQueryAsync(p.Query!,source.Token).ConfigureAwait(false);break;
            }
            acknowledged=true;status=p.Kind==ServerMutation.Kill?"服务器已接受终止请求；刷新列表核对是否已结束。":"服务器已确认管理命令成功。";
            try
            {
                if(p.Kind==ServerMutation.User)
                {
                    users=await client.ListUsersAsync(source.Token).ConfigureAwait(false);
                    if(users.Any(u=>u.Name==p.Target))grants=await client.ListGrantsAsync(p.Target,source.Token).ConfigureAwait(false);
                }
                else if(p.Kind==ServerMutation.Kill)queries=await client.ListRunningQueriesAsync(source.Token).ConfigureAwait(false);
                else tokens=await client.ListMiniTokensAsync(source.Token).ConfigureAwait(false);
            }
            catch{failed=true;status+=" 状态刷新失败，请重新连接或手动刷新。";}
        }
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.TargetMissing||ex.Failure==InfluxFailure.TargetExists)
        {failed=true;status="目标状态已变化或存在同名对象，未执行命令；请刷新。";}
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.Unsupported)
        {failed=true;status="当前后端不支持该操作，或受当前/最后管理员及当前 Token 保护。";}
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.HttpStatus&&(int?)ex.StatusCode is 401 or 403)
        {failed=true;status="认证失败或没有操作权限。";}
        catch(ArgumentException){failed=true;status="参数无效，未执行命令。";}
        catch{failed=true;status="未得到成功确认，实际结果可能未知。请刷新核对，不要直接重试。";}
        finally{source.Dispose();}
        try{dispatcher.Post(()=>
        {
            if(generation!=_generation||!ReferenceEquals(_active.Value,p.Session))return;
            _busy.Value=false;_mutating.Value=false;_request=null;ClearServerConfirmation();
            if(p.Kind!=ServerMutation.Kill)InvalidateOtherQueryTabs(p.Session,true);
            // Refresh failures keep the previously observed list; the status already
            // reports that a manual refresh is required.
            if(p.Kind==ServerMutation.User)
            {
                if(users is not null)_serverUsers.Value=users;
                else if(acknowledged&&p.User?.Operation==UserOperation.Drop)
                    _serverUsers.Value=_serverUsers.Value.Where(u=>u.Name!=p.Target).ToArray();
                // An acknowledged change to grants must never display the old
                // grants as current when the follow-up request fails.
                if(grants is not null)_serverGrants.Value=grants;
                else if(acknowledged||users is not null)_serverGrants.Value=[];
            }
            else if(p.Kind==ServerMutation.Kill){if(queries is not null)_runningQueries.Value=queries;_selectedRunning.Value=null;}
            else {
                if(tokens is not null)_serverTokens.Value=tokens;
                else if(acknowledged&&p.Kind==ServerMutation.RevokeToken&&p.Token is{} revoked)
                    _serverTokens.Value=_serverTokens.Value.Where(t=>t.Id!=revoked.Id).ToArray();
                _selectedToken.Value=null;
                if(created is not null){_newToken.Value=created;_showNewToken.Value=false;}}
            if(failed)Fail(status);else _status.Value=status;
        });}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }
    private void LoadReport(ServerReportKind report)
    {
        if(_busy.Value)return;_serverReport.Value=[];_reportIndex.Value=_reportRow.Value=0;_reportScroll.JumpTo(0,0);
        BeginAdvancedLoad(async(client,token)=>
        {
            var rows=await client.ReadSystemReportAsync(report,token).ConfigureAwait(false);
            return ()=>{_serverReport.Value=rows;_status.Value=$"{(report==ServerReportKind.Diagnostics?"服务器诊断":"服务器统计")}：{rows.Count} 个结果批次。";};
        });
    }
    private void LoadTargetStats()
    {
        if(_busy.Value||_active.Value is not{} s)return;
        string module=_statsModule.Value;
        string? database=s.Profile.MiniInflux&&!string.IsNullOrWhiteSpace(_queryDatabase.Value)?_queryDatabase.Value:null;
        _serverReport.Value=[];_reportIndex.Value=_reportRow.Value=0;_reportScroll.JumpTo(0,0);
        BeginAdvancedLoad(async(client,token)=>
        {
            var rows=await client.ReadStatisticsForAsync(module,database,token).ConfigureAwait(false);
            return ()=>{_serverReport.Value=rows;_status.Value=$"统计 {module}：{rows.Count} 个结果批次。";};
        });
    }
    private void LoadRunning()
    {
        if(_busy.Value)return;_selectedRunning.Value=null;
        BeginAdvancedLoad(async(client,token)=>
        {
            var list=await client.ListRunningQueriesAsync(token).ConfigureAwait(false);
            return ()=>{_runningQueries.Value=list;_status.Value=$"运行查询：{list.Count} 项（实时快照，终止前重新校验）。";};
        });
    }
    private async Task CopyNewTokenAsync(CreatedMiniToken created)
    {
        var clip=Root?.Platform.Clipboard;var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(clip?.IsSupported!=true||dispatcher is null){_status.Value="剪贴板不可用，请手动复制。";return;}
        bool copied=false;long generation=_generation;
        try{copied=await clip.SetTextAsync(created.Secret).ConfigureAwait(false);}catch{}
        try{dispatcher.Post(()=>{if(generation==_generation&&ReferenceEquals(_newToken.Value,created))
            _status.Value=copied?"已复制 Token；请安全保存并清除剪贴板。":"复制失败。";});}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }

    private Node BuildServerPanel()
    {
        var s=_active.Value!;bool enabled=!_busy.Value;bool eligible=s.Profile.Database is null;var d=_serverDraft.Value;
        if(_pendingServer.Value is{} p&&!IsServerDeletion(p))
        {
            bool needs=p.User?.NeedsPassword==true;
            var items=new List<Node>{
                new Text("连接："+s.Profile.Name+" · "+s.Profile.Address),
                new Text(p.Description){Class="status"},
                new Text(_status.Value){Class="note"},
                Field("输入完整目标名称/查询 ID","server-confirm-name",_serverConfirm.Value,v=>_serverConfirm.Value=v,enabled)
            };
            if(needs)
            {
                items.Add(Field("新密码（仅本次操作）","server-password",_serverPassword.Value,v=>_serverPassword.Value=v,enabled,true));
                items.Add(Field("重复新密码","server-password-repeat",_serverPasswordRepeat.Value,v=>_serverPasswordRepeat.Value=v,enabled,true));
            }
            items.Add(new Div{Class="row",Children=[
                ActionButton("server-confirm","确认执行",()=>ConfirmServer(p),enabled&&_serverConfirm.Value==p.Target&&
                    (!needs||_serverPassword.Value.Length>0&&_serverPassword.Value==_serverPasswordRepeat.Value),true),
                ActionButton("server-cancel","取消",ClearServerConfirmation,enabled)
            ]});
            return new Div{Class="panel",Children=[..items]};
        }
        var nodes=new List<Node>{
            new Text("连接："+s.Profile.Name+" · "+s.Profile.Address){Class="note"},
            new Div{Class="status"+(_status.Failed.Value?" status-error":""),Children=[new Text(_status.Value)]}
        };
        if(!eligible){nodes.Add(new Text("限定库连接不可执行服务器级管理。"){Class="note"});return new Div{Class="panel",Children=[..nodes]};}
        if(_serverFocus.Value==ServerFocus.Running)
        {
            BuildRunningQueries(nodes,enabled,s);
            return new Div{Id="server-running-panel",Class="panel",Children=[..nodes]};
        }
        if(_serverFocus.Value is ServerFocus.Diagnostics or ServerFocus.Statistics)
        {
            BuildServerReport(nodes,enabled);
            return new Div{Id=_serverFocus.Value==ServerFocus.Diagnostics?"server-diagnostics-panel":"server-statistics-panel",Class="panel",Children=[..nodes]};
        }
        nodes.Add(new Text(s.Profile.MiniInflux?"MiniInflux 支持命名 Token（read/write/all），不支持运行时 InfluxDB 用户或按库授权。":"InfluxDB 用户与全局/数据库权限；服务器实际鉴权决定是否允许。"){Class="note"});
        nodes.Add(ActionButton("server-refresh-accounts",s.Profile.MiniInflux?"刷新 Token 列表":"刷新用户列表",LoadServerAccounts,enabled));
        nodes.Add(Field("筛选名称","server-filter",_serverFilter.Value,v=>_serverFilter.Value=v,enabled));
        bool Match(string name)=>name.Contains(_serverFilter.Value,StringComparison.OrdinalIgnoreCase);
        if(s.Profile.MiniInflux)
        {
            var matches=_serverTokens.Value.Where(t=>Match(t.Name)).Take(201).ToArray();
            nodes.Add(new Text($"命名 Token（{Math.Min(matches.Length,200)}"+(matches.Length>200?"+": "")+$" / {_serverTokens.Value.Count}）"){Class="section"});
            nodes.Add(DialogScroll(new Div{Class="account-list",Children=matches.Length==0?[new Text(_busy.Value?"正在读取…":"无匹配 Token"){Class="note"}]:
                [..matches.Take(200).Select(t=>(Node)ActionButton("server-token-"+t.Id,t.Name+" · "+t.Permissions+" · "+t.Prefix+(t.CreatedAt is{} stamp?" · "+stamp:""),()=>_selectedToken.Value=t,enabled,_selectedToken.Value==t))]},_dialogAccountScroll,"account-list-scrollbar",Math.Clamp(matches.Length*33+10,44,220)));
            if(_selectedToken.Value is{} selected)
                nodes.Add(ActionButton("server-revoke-token","撤销所选 Token",()=>PrepareServer(new(s,ServerMutation.RevokeToken,selected.Name,$"撤销 Token {selected.Name}（ID {selected.Id}）",Token:selected)),enabled,danger:true));
            nodes.Add(Field("新 Token 名称","server-name",d.Name,v=>EditServer(x=>x with{Name=v}),enabled));
            nodes.Add(new Div{Class="row",Children=[..Enum.GetValues<MiniTokenPermission>().Select(value=>(Node)ActionButton("server-token-permission-"+value,value.ToString().ToLowerInvariant(),()=>EditServer(x=>x with{TokenPermission=value}),enabled,d.TokenPermission==value))]});
            nodes.Add(ActionButton("server-create-token","创建命名 Token",PrepareTokenCreate,enabled&&_newToken.Value is null&&!string.IsNullOrWhiteSpace(d.Name)));
            if(_newToken.Value is{} created)
            {
                nodes.Add(new Text("新 Token 仅创建时返回；关闭弹窗或切换连接会清空，务必先保存。"){Class="note"});
                nodes.Add(new Text(_showNewToken.Value?created.Secret:"••••••••••••••••"){Class="status"});
                nodes.Add(new Div{Class="row",Children=[
                    ActionButton("server-reveal-token",_showNewToken.Value?"隐藏":"显示",()=>_showNewToken.Value=!_showNewToken.Value,enabled),
                    ActionButton("server-copy-token","复制 Token",()=>_=CopyNewTokenAsync(created),enabled),
                    ActionButton("server-clear-token","清除本次 Token",()=>{_newToken.Value=null;_showNewToken.Value=false;},enabled)
                ]});
            }
        }
        else
        {
            var matches=_serverUsers.Value.Where(u=>Match(u.Name)).Take(201).ToArray();
            nodes.Add(new Text($"用户列表（{Math.Min(matches.Length,200)}"+(matches.Length>200?"+":"")+$" / {_serverUsers.Value.Count}）"){Class="section"});
            nodes.Add(DialogScroll(new Div{Class="account-list",Children=matches.Length==0?[new Text(_busy.Value?"正在读取…":"无匹配用户"){Class="note"}]:
                [..matches.Take(200).Select(user=>(Node)ActionButton("server-user-"+user.Name,user.Name+(user.Administrator?" · 管理员":" · 普通用户"),()=>EditServer(x=>x with{Name=user.Name}),enabled,d.Name==user.Name))]},_dialogAccountScroll,"account-list-scrollbar",Math.Clamp(matches.Length*33+10,44,220)));
            bool existing=_serverUsers.Value.Any(u=>u.Name==d.Name);
            nodes.Add(Field("用户名称","server-name",d.Name,v=>EditServer(x=>x with{Name=v}),enabled));
            nodes.Add(new CheckBoxCtl{Id="server-admin",IsChecked=d.Admin,IsEnabled=enabled&&!existing,IsCheckedChanged=v=>EditServer(x=>x with{Admin=v==true}),Children=[new Text("创建为全局管理员")]});
            nodes.Add(new Div{Class="row",Children=[
                ActionButton("server-create-user","创建用户",()=>PrepareUser(UserOperation.Create),enabled&&!existing&&!string.IsNullOrWhiteSpace(d.Name)),
                ActionButton("server-drop-user","删除用户",()=>PrepareUser(UserOperation.Drop),enabled&&existing,danger:true),
                ActionButton("server-set-password","修改密码",()=>PrepareUser(UserOperation.SetPassword),enabled&&existing),
                ActionButton("server-grant-admin","授予管理员",()=>PrepareUser(UserOperation.GrantAdministrator),enabled&&existing),
                ActionButton("server-revoke-admin","撤销管理员",()=>PrepareUser(UserOperation.RevokeAdministrator),enabled&&existing)
            ]});
            nodes.Add(new Text(existing?$"所选用户：{d.Name} · "+(_serverUsers.Value.First(u=>u.Name==d.Name).Administrator?"管理员":"普通用户"):"未选择已有用户"){Class="section"});
            nodes.Add(ActionButton("server-load-grants","读取所选用户数据库权限",LoadServerGrants,enabled&&existing));
            if(_serverGrants.Value.Count>200)nodes.Add(new Text("仅展示前 200 条授权，可直接填写准确数据库名操作。"){Class="note"});
            foreach(var grant in _serverGrants.Value.Take(200))
                nodes.Add(ActionButton("server-grant-"+grant.Database,grant.Database+" · "+grant.Privilege,()=>EditServer(x=>x with{Db=grant.Database}),enabled&&existing));
            nodes.Add(Field("数据库权限目标","server-grant-db",d.Db,v=>EditServer(x=>x with{Db=v}),enabled&&existing));
            nodes.Add(ActionButton("server-use-db","使用左侧选库",()=>EditServer(x=>x with{Db=_queryDatabase.Value}),enabled&&existing&&!string.IsNullOrEmpty(_queryDatabase.Value)));
            nodes.Add(new Div{Class="row",Children=[..Enum.GetValues<DatabasePrivilege>().Select(value=>(Node)ActionButton("server-privilege-"+value,value.ToString(),()=>EditServer(x=>x with{Privilege=value}),enabled&&existing,d.Privilege==value))]});
            nodes.Add(new Div{Class="row",Children=[
                ActionButton("server-grant-db-submit","授予数据库权限",()=>PrepareUser(UserOperation.Grant),enabled&&existing),
                ActionButton("server-revoke-db-submit","撤销数据库权限",()=>PrepareUser(UserOperation.Revoke),enabled&&existing)
            ]});
            nodes.Add(new Text("全局管理员权限高于按库权限。修改当前用户密码后需重新连接；禁止删除当前用户或撤销其管理员权限，保护最后一名管理员。"){Class="note"});
        }
        return new Div{Class="panel",Children=[..nodes]};
    }
    private void BuildServerReport(List<Node> nodes,bool enabled)
    {
        bool stats=_serverFocus.Value==ServerFocus.Statistics;
        nodes.Add(new Div{Class="row",Children=[
            ActionButton(stats?"server-stats":"server-diagnostics","刷新",()=>LoadReport(stats?ServerReportKind.Statistics:ServerReportKind.Diagnostics),enabled)
        ]});
        if(stats)
        {
            nodes.Add(Field("统计模块","server-stats-module",_statsModule.Value,v=>_statsModule.Value=v,enabled));
            nodes.Add(ActionButton("server-target-stats","按模块读取",LoadTargetStats,enabled&&!string.IsNullOrWhiteSpace(_statsModule.Value)));
        }
        var reports=_serverReport.Value;
        if(reports.Count>0&&_reportIndex.Value<reports.Count)
        {
            var report=reports[_reportIndex.Value];var p=report.Page;
            nodes.Add(new Text($"结果批次 {_reportIndex.Value+1}/{reports.Count} · {report.SeriesName} · {p.RowCount} 行/{p.Columns.Count} 列"){Class="section"});
            int rowWindow=Math.Clamp(256/Math.Max(1,p.Columns.Count),1,25);
            void ResetReportRows(){_reportRow.Value=0;_reportScroll.JumpTo(0,0);}
            nodes.Add(new Div{Class="row",Children=[
                ActionButton("report-prev","上一批",()=>{_reportIndex.Value--;ResetReportRows();},enabled&&_reportIndex.Value>0),
                ActionButton("report-next","下一批",()=>{_reportIndex.Value++;ResetReportRows();},enabled&&_reportIndex.Value+1<reports.Count),
                ActionButton("report-prev-row","上一组行",()=>{_reportRow.Value-=rowWindow;_reportScroll.JumpTo(0,0);},enabled&&_reportRow.Value>=rowWindow),
                ActionButton("report-next-row","下一组行",()=>{_reportRow.Value+=rowWindow;_reportScroll.JumpTo(0,0);},enabled&&_reportRow.Value+rowWindow<p.RowCount),
                ActionButton("report-properties","属性 / 值",()=>{_reportJson.Value=false;_reportScroll.JumpTo(0,0);},enabled,!_reportJson.Value),
                ActionButton("report-json","JSON",()=>{_reportJson.Value=true;_reportScroll.JumpTo(0,0);},enabled,_reportJson.Value),
                ActionButton("report-copy-json","复制本批 JSON",()=>_=CopyReportJsonAsync(report),enabled)
            ]});
            if(p.RowCount>0)nodes.Add(new Text($"第 {_reportRow.Value+1}–{Math.Min(p.RowCount,_reportRow.Value+rowWindow)} 行 · 全部属性"){Class="note"});
            var display=new List<Node>();
            if(_reportJson.Value)
            {
                string json=ServerReportJson.Format(report,_reportRow.Value,rowWindow);
                if(json.Length>128*1024)display.Add(new Text("当前 JSON 预览过大，请复制本批 JSON 查看完整内容。"){Class="note"});
                else display.Add(new Text(json){Id="report-json-text",Class="report-json"});
            }
            else
            {
                if(report.Tags.Count>0)
                {
                    display.Add(new Text("标签"){Class="section"});
                    for(int i=0;i<report.Tags.Count;i++)display.Add(ReportProperty("tag-"+i,report.Tags[i].Key,report.Tags[i].Value));
                }
                if(p.RowCount==0)display.Add(new Text("该结果项无数据。"){Class="note"});
                for(int row=_reportRow.Value;row<Math.Min(p.RowCount,_reportRow.Value+rowWindow);row++)
                {
                    if(p.RowCount>1)display.Add(new Text("第 "+(row+1)+" 行"){Class="section"});
                    for(int col=0;col<p.Columns.Count;col++)
                    {
                        var value=p.GetValue(row,col);
                        string raw=value.Kind==ResultValueKind.Missing?"(缺失)":value.Kind==ResultValueKind.Null?"NULL":value.Value??"";
                        // Avoid huge visual text nodes; JSON copy retains full redacted data.
                        if(raw.Length>4096){int take=char.IsHighSurrogate(raw[4095])?4095:4096;raw=raw[..take]+"…";}
                        display.Add(ReportProperty($"{row}-{col}",p.Columns[col],raw));
                    }
                }
            }
            nodes.Add(DialogScroll(new Div{Id="server-report-list",Class="server-report-list",Children=[..display]},_reportScroll,"server-report-scrollbar",100));
        }
        else nodes.Add(new Text(_busy.Value?"正在读取…":"无统计或诊断数据"){Class="empty-result"});
    }

    private static Node ReportProperty(string id,string key,string value)=>new Div{Id="report-property-"+id,Class="report-property",Children=[
        new Text(key){Class="report-property-key"},new Text(value.Length==0?"(空字符串)":value){Class="report-property-value"}
    ]};

    private async Task CopyReportJsonAsync(QueryStreamChunk report)
    {
        if(_busy.Value||_reportIndex.Value>=_serverReport.Value.Count||!ReferenceEquals(report,_serverReport.Value[_reportIndex.Value]))return;
        var clipboard=Root?.Platform.Clipboard;var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(clipboard?.IsSupported!=true||dispatcher is null){_status.Value="剪贴板不可用。";return;}
        bool ok=false;long generation=_generation;
        try{string json=await Task.Run(()=>ServerReportJson.Format(report)).ConfigureAwait(false);ok=await clipboard.SetTextAsync(json).ConfigureAwait(false);}catch{}
        try{dispatcher.Post(()=>{if(generation==_generation&&_reportIndex.Value<_serverReport.Value.Count&&ReferenceEquals(report,_serverReport.Value[_reportIndex.Value]))
            _status.Value=ok?"已复制本批脱敏 JSON。":"复制 JSON 失败。";});}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }

    private void BuildRunningQueries(List<Node> nodes,bool enabled,WorkspaceSession s)
    {
        nodes.Add(ActionButton("server-running","刷新运行查询",LoadRunning,enabled));
        nodes.Add(new Text($"当前运行查询：{_runningQueries.Value.Count} 项"){Class="section"});
        nodes.Add(Field("筛选 ID、数据库或查询","server-running-filter",_runningFilter.Value,v=>{_runningFilter.Value=v;_selectedRunning.Value=null;},enabled));
        var matches=_runningQueries.Value.Where(q=>q.Id.ToString(CultureInfo.InvariantCulture).Contains(_runningFilter.Value)||q.Database.Contains(_runningFilter.Value,StringComparison.OrdinalIgnoreCase)||q.Query.Contains(_runningFilter.Value,StringComparison.OrdinalIgnoreCase)).Take(201).ToArray();
        if(matches.Length==0)nodes.Add(new Text(_busy.Value?"正在读取…":_runningQueries.Value.Count==0?"当前没有运行中的查询":"无匹配查询"){Class="empty-result"});
        if(matches.Length>200)nodes.Add(new Text("仅显示前 200 个匹配项，请继续筛选。"){Class="note"});
        foreach(var q in matches.Take(200))
            nodes.Add(ActionButton("server-query-"+q.Id,$"#{q.Id} · {q.Database} · {q.Host} · {q.Duration} · {q.Status} · "+new ResultValue(ResultValueKind.String,q.Query).DisplayText(120),
                ()=>_selectedRunning.Value=q,enabled,_selectedRunning.Value==q));
        if(_selectedRunning.Value is{} selected)
        {
            nodes.Add(new Text(new ResultValue(ResultValueKind.String,selected.Query).DisplayText(4096)){Class="status"});
            nodes.Add(ActionButton("server-kill","终止所选查询",()=>PrepareServer(new(s,ServerMutation.Kill,selected.Id.ToString(CultureInfo.InvariantCulture),$"终止查询 #{selected.Id} · {selected.Database} · {selected.Host} · {selected.Duration} · "+new ResultValue(ResultValueKind.String,selected.Query).DisplayText(500),Query:selected)),enabled&&selected.CanKill));
        }
        nodes.Add(new Text("身份无法重新确认、超过 30 秒或查询已结束时拒绝 KILL；本地取消 HTTP 不等于服务器 KILL。"){Class="note"});
    }
}
