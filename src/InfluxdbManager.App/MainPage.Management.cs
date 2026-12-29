using AwAUI.UI;
using AwAUI.Controls;
using AwAUI.Threading;
using InfluxdbManager.Core;
using CheckBoxCtl = AwAUI.Controls.CheckBox;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private sealed record ManagementDraft(string Name = "", string Policy = "", string Duration = "30d",
        string Replication = "1", string ShardDuration = "", bool Default = false);
    private sealed record PendingManagement(WorkspaceSession Session, ManagementCommand Command,bool ReturnToQuery=false);
    private readonly State<ManagementDraft> _managementDraft = new(new());
    private readonly State<PendingManagement?> _pendingManagement = new((PendingManagement?)null);
    private readonly State<string> _confirmManagementText = new("");
    private readonly State<bool> _managementMode = new(false);
    private readonly State<bool> _createDatabaseMode = new(false);
    private readonly State<bool> _retentionOnly = new(false);
    private readonly State<bool> _mutating = new(false);

    private void ResetManagement()
    {
        _managementDialogScroll.JumpTo(0,0);
        _managementMode.Value = false;
        _createDatabaseMode.Value = false;
        _retentionOnly.Value=false;
        _writeMode.Value=false;
        ResetWrite();
        _serverMode.Value = false;
        ResetServer();
        _advancedMode.Value = false;
        ResetAdvanced();
        ResetMeasurementSearch();
        _managementDraft.Value = new();
        _pendingManagement.Value = null;
        _confirmManagementText.Value = "";
    }

    private void OpenManagement()
    {
        if (_busy.Value || _active.Value is null) return;
        CloseMetadataView();
        ResetManagement();
        _managementMode.Value = true;
        _status.Value = "核对当前连接及数据库后执行管理操作。";
    }

    private void OpenRetentionManagement()
    {
        if(_busy.Value||_active.Value is null||string.IsNullOrWhiteSpace(_queryDatabase.Value))return;
        OpenManagement();_retentionOnly.Value=true;StartQuery(QueryAction.Retention);
    }

    private void OpenCreateDatabase()
    {
        if (_busy.Value || _mutating.Value || _active.Value is not { Profile.Database: null }) return;
        OpenManagement();
        _createDatabaseMode.Value = true;
        _status.Value = "填写新数据库名称。创建后自动刷新连接对象。";
    }

    private bool DatabaseExists(string name)=>!string.IsNullOrWhiteSpace(name)&&
        _databases.Value.Contains(name,StringComparer.Ordinal);
    private Node BuildCreateDatabasePanel(bool enabled, WorkspaceSession session, ManagementDraft draft)
    {
        bool exists=DatabaseExists(draft.Name);
        var items=new List<Node>{
            new Text("连接：" + session.Profile.Name + " · " + session.Profile.Address) { Class = "note" },
            new Text(_status.Value) { Class = "status" + (_status.Failed.Value ? " status-error" : "") },
            Field("数据库名称", "manage-db-name", draft.Name, v => EditManagement(x => x with { Name = v }), enabled)
        };
        if(exists)items.Add(new Text("该数据库已存在；无需再次创建，服务器不会产生新库。"){Class="note"});
        items.Add(new Div { Class = "row", Children = [
            ActionButton("manage-create-db", "创建数据库", () => PrepareManagement(() => ManagementCommand.CreateDatabase(draft.Name)),
                enabled && !string.IsNullOrWhiteSpace(draft.Name) && !exists, true)
        ] });
        return new Div { Id = "create-database-panel", Class = "panel", Children = [..items] };
    }

    private void EditManagement(Func<ManagementDraft, ManagementDraft> edit)
    {
        if (_busy.Value) return;
        _managementDraft.Value = edit(_managementDraft.Value);
        _pendingManagement.Value = null;
        _confirmManagementText.Value = "";
    }

    private void SelectPolicy(QueryResultPage page, int row)
    {
        string Get(string name)
        {
            int col = Array.IndexOf(page.Columns.ToArray(), name);
            return col < 0 ? "" : page.GetValue(row, col).Value ?? "";
        }
        EditManagement(d => d with { Policy = Get("name"), Duration = Get("duration"),
            Replication = Get("replicaN"), ShardDuration = _active.Value?.Profile.MiniInflux == true ? "" : Get("shardGroupDuration"), Default = false });
    }

    private void PrepareManagement(Func<ManagementCommand> create,bool returnToQuery=false)
    {
        if (_busy.Value || !_managementMode.Value || _active.Value is not { } session) return;
        _pendingManagement.Value = null;
        _confirmManagementText.Value = "";
        try
        {
            var command = create();
            if (command.RequiresExtendedRetentionOptions && session.Profile.MiniInflux)
                throw new NotSupportedException("MiniInflux 不支持副本数/分片时长设置。");
            if (command.RequiresUnrestricted && session.Profile.Database is not null)
                throw new ArgumentException("限定库连接不能执行此服务器级管理命令。");
            if (!command.ServerScoped && command.Database != _queryDatabase.Value)
                throw new ArgumentException("目标库已变更。");
            _managementDialogScroll.JumpTo(0,0);
            _pendingManagement.Value = new(session, command,returnToQuery);
            _status.Value = command.IsBackfill ? "回填会写入目标 RP，相同时间/标签/字段可能覆盖已有值；请核对完整时间范围。" :
                command.CqOperation==1 ? "连续查询创建后会周期性写入目标测量，相同时间/标签/字段可能覆盖已有值，请核对目标。" :
                command.CqOperation==2 ? "删除 CQ 调度，不删除已生成的目标数据。" :
                command.Selection is not null ? "将跨 RP 删除所有满足 AND 标签条件的 Series，请核对条件。" :
                command.CreatesRetentionPolicy && command.Destructive ? "将新建保留策略并设为默认；此后未指定 RP 的写入可能进入该策略，请核对目标。" :
                command.Destructive ? "请核对目标。此操作可能永久删除数据或缩短保留周期。" : "请核对目标和命令后确认执行。";
        }
        catch (NotSupportedException) { Fail("MiniInflux 不支持此副本数或分片组时长设置。"); }
        catch (ArgumentException) { Fail("参数无效，请核对目标名称、标签条件、聚合字段与唯一别名、时间桶、时长和副本数。RP 时长示例 30d、12h、INF。"); }
    }

    private void ConfirmManagement(PendingManagement pending)
    {
        if (_busy.Value || !_managementMode.Value || !ReferenceEquals(_pendingManagement.Value, pending) ||
            !ReferenceEquals(_active.Value, pending.Session)) return;
        var command = pending.Command;
        if (!command.ServerScoped && command.Database != _queryDatabase.Value) return;
        if(IsDeletion(command)&&command.ServerScoped&&
            (pending.Session.Profile.Database is not null||command.Database!=_queryDatabase.Value||!_databases.Value.Contains(command.Database)))return;
        if (NeedsTypedConfirmation(command) && !string.Equals(_confirmManagementText.Value, command.Target, StringComparison.Ordinal)) return;
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { Fail("UI 调度器不可用。"); return; }
        InvalidateRequest();
        _mutating.Value = true; _busy.Value = true;
        var source = new CancellationTokenSource();
        _request = source;
        _status.Value = command.IsBackfill ? "正在执行回填（最长等待 10 分钟）；请勿关闭或重复执行，超时不代表服务器未写入。" : "正在执行管理命令；不要关闭程序。";
        _ = ExecuteManagementAsync(pending, source, _generation, dispatcher);
    }

    private async Task ExecuteManagementAsync(PendingManagement pending, CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        var command = pending.Command;
        string status;
        bool failed = false;
        bool acknowledged = false;
        IReadOnlyList<string>? databases = null;
        IReadOnlyList<string>? measurements = null;
        QueryResultPage? policies = null;
        IReadOnlyList<ContinuousQueryInfo>? cqs = null;
        try
        {
            var result = await pending.Session.Client.ExecuteManagementAsync(command, source.Token).ConfigureAwait(false);
            acknowledged = true;
            status = "服务器已确认命令成功。";
            if(command.IsBackfill) status += result.Written is long count ? $" 服务器报告写入 {count} 行。" : " 服务器未返回写入行数，请查询目标核对。";
            try
            {
                if (command.ServerScoped)
                    databases = await pending.Session.Client.ListDatabasesAsync(source.Token).ConfigureAwait(false);
                else
                {
                    policies = await pending.Session.Client.ListRetentionPoliciesAsync(command.Database, source.Token).ConfigureAwait(false);
                    measurements = await pending.Session.Client.ListMeasurementsPageAsync(command.Database, 0, source.Token).ConfigureAwait(false);
                    if(command.CqOperation!=0) cqs=await pending.Session.Client.ListContinuousQueriesAsync(command.Database,source.Token).ConfigureAwait(false);
                }
            }
            catch { failed=true; status += " 元数据刷新失败，请手动刷新。"; }
        }
        catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.HttpStatus && (int?)ex.StatusCode is 401 or 403)
        { failed = true; status = "认证失败或无管理权限；未获得成功确认。"; }
        catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.Unsupported)
        { failed = true; status = "服务器未提供副本/分片组时长管理能力，未发送变更命令。"; }
        catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.AmbiguousTarget)
        { failed = true; status = "所选 Series 的标签条件还匹配其他 Series，已拒绝删除，未发送变更命令。"; }
        catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.TargetMissing)
        { failed = true; status = "目标库、策略、Series 或 CQ 不存在/已变化，未发送变更命令。请刷新核对。"; }
        catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.TargetExists)
        { failed = true; status = "目标对象已存在，未发送创建命令。请刷新核对。"; }
        catch (InfluxClientException ex) when (ex.Failure == InfluxFailure.ServerError)
        { failed = true; status = "服务器拒绝命令（可能不支持或参数无效），请刷新确认实际状态。"; }
        catch
        { failed = true; status = "未获得服务器成功确认，执行结果可能未知。请刷新核对，不要直接重试。"; }
        finally { source.Dispose(); }
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, pending.Session)) return;
                _mutating.Value = false; _busy.Value = false; _request = null;
                // Even an ambiguous outcome invalidates affected object/result snapshots.
                InvalidateOtherQueryTabs(pending.Session,command.ServerScoped);
                if(measurements is not null&&command.Database==_queryDatabase.Value&&ExpandBranch(pending.Session,command.Database) is not null)
                    CompleteBranch(pending.Session,command.Database,0,measurements);
                ResetMeasurementObjects(); ResetResult(dropCache: true);
                _measurement.Value = "";
                // A failed metadata refresh must not erase the last known list;
                // the status already tells the user that a manual refresh is due.
                bool droppedCurrentDb=command.ServerScoped&&command.Destructive&&command.Database==_queryDatabase.Value;
                if (policies is not null) _retention.Value = policies;
                else if (droppedCurrentDb) _retention.Value = null;
                if (command.ServerScoped)
                {
                    if (databases is not null)
                    {
                        _databases.Value = databases;SynchronizeDatabaseList(pending.Session,_databases.Value,true);
                    }
                    else
                    {
                        if (command.Destructive && acknowledged)
                            _databases.Value = _databases.Value.Where(name => name != command.Database).ToArray();
                        // Keep all tabs' last known database catalog in sync, but
                        // mark it unverified so switching tabs triggers a refresh.
                        SynchronizeDatabaseList(pending.Session,_databases.Value,false);
                    }
                    if (command.Destructive && command.Database == _queryDatabase.Value)
                        _queryDatabase.Value = "";
                    if (acknowledged && !command.Destructive && databases?.Contains(command.Database) == true)
                        _queryDatabase.Value = command.Database;
                }
                SelectTreeTarget(string.IsNullOrEmpty(_queryDatabase.Value)?new(pending.Session):new(pending.Session,_queryDatabase.Value));
                _managementDraft.Value = new();
                ClearAdvancedResults();
                if(cqs is not null) _continuousQueries.Value=cqs;
                if(pending.ReturnToQuery || (_createDatabaseMode.Value && acknowledged))ResetManagement();
                if (failed) _status.Fail(status); else _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private static bool NeedsTypedConfirmation(ManagementCommand command) => !IsDeletion(command)&&(command.Destructive || command.CqOperation==1);

    // A management surface is a modal owned by the current connection. The
    // query splitter/editor/result collection remains mounted behind it.
    private Node BuildManagementDialog()
    {
        if(!_queryMode.Value||!_managementMode.Value||_active.Value is not{} session||
            (_pendingManagement.Value is{} pending&&IsDeletion(pending.Command))||
            (_pendingServer.Value is{} server&&IsServerDeletion(server)))
            return new Div{Style="display:none;"};
        string title=_pendingManagement.Value is not null?"确认管理命令":_pendingServer.Value is not null?"确认服务器管理命令":_measurementSearchTarget.Value is not null?"查找测量":_createDatabaseMode.Value?"创建数据库":_serverMode.Value?
            ServerDialogTitle(session):
            _writeMode.Value?"数据写入 / Line Protocol":_advancedMode.Value?AdvancedDialogTitle():_retentionOnly.Value?"保留策略管理":"数据库管理";
        return new ResizableDialog{DialogId="management-dialog",Title=title,CanClose=!_busy.Value&&!_mutating.Value,
            CloseRequested=ResetManagement,CloseId="back-to-query",
            Children=[new Div{Id="management-dialog-body",Key=title,Class="management-dialog-body",Children=[
                DialogScroll((Div)BuildManagementPanel(),_managementDialogScroll,"management-scrollbar"),
                _busy.Value?new Div{Class="management-footer",Children=[
                    new Text(_busy.Value?_status.Value:""){Class="note management-footer-status"},
                    _busy.Value&&!_mutating.Value?ActionButton("management-cancel-operation","取消读取",()=>{if(_busy.Value&&!_mutating.Value)try{_request?.Cancel();}catch(ObjectDisposedException){}}):new Div{Style="display:none;"}
                ]}:new Div{Style="display:none;"}
            ]}]};
    }

    private Node BuildManagementPanel()
    {
        bool enabled = !_busy.Value;
        var session = _active.Value!;
        var db = _queryDatabase.Value;
        var d = _managementDraft.Value;
        bool unscoped = session.Profile.Database is null;
        bool extended = !session.Profile.MiniInflux;
        bool dbSelected = !string.IsNullOrWhiteSpace(db);
        bool actualDb = _databases.Value.Contains(db);
        bool existingPolicy = ColumnValues(_retention.Value, "name").Contains(d.Policy);
        int Replication() => int.TryParse(d.Replication, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0;
        if (_pendingManagement.Value is { } pending&&!IsDeletion(pending.Command))
        {
            var command = pending.Command;
            var confirmNodes = new List<Node> {
                new Text("连接：" + session.Profile.Name + " · " + session.Profile.Address),
                new Div { Class = "status" + (_status.Failed.Value ? " status-error" : ""), Children = [new Text(_status.Value)] }
            };
            // Full command and connection are shown in the confirmation, never just an ambiguous name.
            confirmNodes.Add(new Text("待确认：库 " + command.Database + " · 对象 " + command.Target) { Class = "section" });
            confirmNodes.Add(new Text(command.Sql) { Class = "status" });
            if (NeedsTypedConfirmation(command))
                confirmNodes.Add(Field("输入完整对象名确认变更", "manage-confirm-name", _confirmManagementText.Value,
                    v => _confirmManagementText.Value = v, enabled));
            confirmNodes.Add(new Div { Class = "row", Children = [
                ActionButton("manage-confirm", "确认执行", () => ConfirmManagement(pending), enabled &&
                    (!NeedsTypedConfirmation(command) || _confirmManagementText.Value == command.Target), true),
                ActionButton("manage-cancel", "取消命令", () => { _pendingManagement.Value = null; _confirmManagementText.Value = ""; }, enabled)
            ] });
            return new Div { Class = "panel", Children = [..confirmNodes] };
        }
        if(_measurementSearchTarget.Value is not null) return BuildMeasurementSearchPanel();
        if(_createDatabaseMode.Value) return BuildCreateDatabasePanel(enabled, session, d);
        if(_writeMode.Value) return BuildWritePanel();
        if(_serverMode.Value) return BuildServerPanel();
        if(_advancedMode.Value) return BuildAdvancedManagementPanel();
        var nodes = new List<Node> {
            new Text("连接：" + session.Profile.Name + " · " + session.Profile.Address) { Class = "note" },
            new Text("当前库：" + (dbSelected ? db : "未选择")) { Class = "note" },
            new Text(_status.Value) { Class = "status"+(_status.Failed.Value?" status-error":"") }
        };
        if(!_retentionOnly.Value)
        {
            nodes.AddRange([
                ActionButton("manage-reload-dbs","刷新数据库",()=>StartQuery(QueryAction.Databases),enabled),
                Field("新数据库名称","manage-db-name",d.Name,v=>EditManagement(x=>x with{Name=v}),enabled&&unscoped),
                new Div{Class="row",Children=[
                    ActionButton("manage-create-db","创建数据库",()=>PrepareManagement(()=>ManagementCommand.CreateDatabase(d.Name)),
                        enabled&&unscoped&&!string.IsNullOrWhiteSpace(d.Name)&&!DatabaseExists(d.Name)),
                    ActionButton("manage-drop-db","删除当前数据库",()=>PrepareManagement(()=>ManagementCommand.DropDatabase(db)),enabled&&unscoped&&actualDb,danger:true)
                ]},
                new Text(unscoped?DatabaseExists(d.Name)?"该数据库已存在；无需再次创建。":"当前库由打开弹窗前选中的对象决定。":"限定库连接不能创建或删除数据库。"){Class="note"}
            ]);
            return new Div{Id="database-management-panel",Class="panel",Children=[..nodes]};
        }
        nodes.Add(ActionButton("manage-reload-rps","刷新保留策略",()=>StartQuery(QueryAction.Retention),enabled&&dbSelected));
        if (_retention.Value is { } page)
        {
            for (int i = 0; i < page.RowCount; i++)
            {
                int row = i;
                string name = ColumnValues(page, "name").ElementAtOrDefault(i) ?? "";
                // The old single centered button could be wider than the viewport.
                // Keep the entire row clickable, but lay out the name and every
                // property as separate wrapping text rather than one unbreakable label.
                var button=ActionButton("manage-rp-"+i,name,()=>SelectPolicy(page,row),enabled,name==d.Policy);
                button.Class="rp-policy-row";
                button.AriaLabel=name;
                button.Children=[new Div{Class="rp-policy-content",Children=[
                    new Text(name){Class="rp-policy-name"},
                    new Div{Class="rp-policy-properties",Children=[..page.Columns.Select((col,index)=>(Node)
                        new Text(col+"="+page.GetValue(row,index).DisplayText(100)){Class="rp-policy-property"}).Where((_,index)=>page.Columns[index]!="name")]}
                ]}];
                nodes.Add(button);
            }
        }
        nodes.AddRange([
            Field("策略名称", "manage-rp-name", d.Policy, v => EditManagement(x => x with { Policy = v }), enabled && dbSelected),
            Field("保留时长（如 30d、INF）", "manage-duration", d.Duration, v => EditManagement(x => x with { Duration = v }), enabled && dbSelected),
            Field("副本数", "manage-replication", d.Replication, v => EditManagement(x => x with { Replication = v }), enabled && dbSelected && extended),
            Field("分片组时长（留空使用服务器默认/保留现值）", "manage-shard-duration", d.ShardDuration, v => EditManagement(x => x with { ShardDuration = v }), enabled && dbSelected && extended),
            new Text(extended ? "高级 RP 参数需服务器支持；发送前检查响应结构。" : "MiniInflux：副本固定为 1，不支持单独指定分片组时长。") { Class = "note" },
            new CheckBoxCtl { Id = "manage-default", IsChecked = d.Default, IsEnabled = enabled && dbSelected,
                IsCheckedChanged = v => EditManagement(x => x with { Default = v == true }), Children = [new Text("设为默认保留策略")] },
            new Div { Class = "row", Children = [
                ActionButton("manage-create-rp", "创建策略", () => PrepareManagement(() => ManagementCommand.CreateRetentionPolicy(db,d.Policy,d.Duration,Replication(),d.ShardDuration,d.Default)),
                    enabled && dbSelected && !string.IsNullOrWhiteSpace(d.Policy) && !existingPolicy),
                ActionButton("manage-alter-rp", "修改策略", () => PrepareManagement(() => ManagementCommand.AlterRetentionPolicy(db,d.Policy,d.Duration,Replication(),d.ShardDuration,d.Default)), enabled && dbSelected && existingPolicy),
                ActionButton("manage-drop-rp", "删除策略", () => PrepareManagement(() => ManagementCommand.DropRetentionPolicy(db,d.Policy)), enabled && dbSelected && existingPolicy,danger:true)
            ] }
        ]);
        return new Div{Id="retention-management-panel",Class="panel",Children=[..nodes]};
    }
}
