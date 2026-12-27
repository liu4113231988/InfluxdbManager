using AwAUI.Controls;
using AwAUI.UI;
using AwAUI.Threading;
using InfluxdbManager.Core;
using ButtonCtlAlias = AwAUI.Controls.Button;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private sealed record ObjectTarget(WorkspaceSession Session,string? Database=null,string? Measurement=null);
    private enum ObjectCommand { Refresh,PreviousMeasurements,NextMeasurements,SearchMeasurements,NewQuery,QueryRetention,CreateDatabase,Retention,ManageRetention,Users,Running,Statistics,Diagnostics,Disconnect,ContinuousQueries,Backfill,DropDatabase,TagKeys,TagValues,FieldKeys,Series,ManageSeries,DropMeasurement,DropSeries,Write }
    private sealed record ObjectAction(ObjectCommand Command,string Label,string Icon,bool Enabled=true,bool Destructive=false);
    private readonly State<ObjectTarget?> _treeSelection=new((ObjectTarget?)null);
    private readonly State<QueryAction?> _metadataView=new((QueryAction?)null);
    private readonly State<int> _metadataRow=new(0),_metadataColumn=new(0);
    private sealed record MetadataCell(QueryResultPage Page,int Row,int Column);
    private readonly State<MetadataCell?> _metadataCell=new((MetadataCell?)null);
    private ObjectTarget? _rpQueryTarget;

    private ObjectTarget? CurrentTreeTarget()
    {
        var selected=_treeSelection.Value;
        if(selected is not null&&_sessions.Value.Contains(selected.Session))return selected;
        return _active.Value is{} s?new(s):null;
    }
    private void SelectTreeTarget(ObjectTarget t)=>_treeSelection.Value=t;
    private void CloseMetadataView(){bool restore=_metadataView.Value is not null;ResetFullDirectory();_rpQueryTarget=null;_metadataView.Value=null;_metadataRow.Value=_metadataColumn.Value=0;_metadataCell.Value=null;if(restore)SyncResultScroll();}

    // Opening the menu selects only the displayed node. It does not activate a connection,
    // switch a database, replace a query, fetch anything, or prepare any mutation.
    private Node ContextTreeRow(ButtonCtlAlias row,ObjectTarget target)
    {
        row.AriaLabel=target.Measurement??target.Database??target.Session.Profile.Name;
        var actions=ObjectActions(target);
        return new ContextMenu{
            Key="context-"+row.Id,
            IsOpenChanged=open=>{if(open&&_sessions.Value.Contains(target.Session))SelectTreeTarget(target);},
            Children=[new Div{Class="tree-context-target",Children=[row]}],
            Items=[..actions.Select(a=>(Node)new MenuItem{
                Key=a.Command,IsEnabled=a.Enabled,TextValue=a.Label,AriaLabel=a.Label,
                Class=a.Destructive?"object-menu-danger":"object-menu-item",
                Header=new Div{Id="object-action-"+a.Command,Class="object-menu-header",Children=[WorkbenchGlyph(a.Icon,16),new Text(a.Label)]},
                OnClick=_=>InvokeObjectCommand(target,a.Command)
            })]
        };
    }

    private IReadOnlyList<ObjectAction> ObjectActions(ObjectTarget t)
    {
        var s=t.Session;
        bool active=ReferenceEquals(s,_active.Value);
        bool idle=!_busy.Value&&!_mutating.Value&&!_managementMode.Value&&_sessions.Value.Contains(s);
        bool unscoped=s.Profile.Database is null;
        bool actualDb=t.Database is not null&&active&&_databases.Value.Contains(t.Database);
        bool scopedValid=t.Database is not null&&(unscoped||StringComparer.Ordinal.Equals(s.Profile.Database,t.Database));
        var branch=GetBranch(s,t.Database);
        bool actualMeasurement=t.Measurement is not null&&actualDb&&branch?.Loaded==true&&branch.Names.Contains(t.Measurement);
        bool dbAction=idle&&active&&scopedValid&&(actualDb||!unscoped);
        bool measurementAction=dbAction&&t.Measurement is not null&&(actualMeasurement||_queryDatabase.Value==t.Database&&_measurement.Value==t.Measurement);
        ObjectAction A(ObjectCommand cmd,string label,string icon,bool enabled=true,bool destructive=false)=>new(cmd,label,icon,idle&&enabled,destructive);
        if(t.Database is null)
            return [
                A(ObjectCommand.Refresh,"刷新数据库","refresh"),
                A(ObjectCommand.CreateDatabase,"创建数据库…","database-new",unscoped),
                A(ObjectCommand.Retention,"查看保留策略（按库）","retention"),
                A(ObjectCommand.Users,s.Profile.MiniInflux?"查看命名 Token":"查看用户","users",unscoped),
                A(ObjectCommand.Running,"运行查询","queries",unscoped),
                A(ObjectCommand.Statistics,"统计信息","stats",unscoped),
                A(ObjectCommand.Diagnostics,"诊断信息","diagnostics",unscoped),
                A(ObjectCommand.Disconnect,"断开连接","disconnect")
            ];
        if(t.Measurement is null)
            return [
                A(ObjectCommand.Refresh,"刷新测量","refresh",dbAction),
                ..(active&&branch?.Loaded==true&&(branch.Offset>0||branch.Names.Count==200)?
                    new[]{A(ObjectCommand.PreviousMeasurements,"上一页测量","up",dbAction&&branch.Offset>0),
                        A(ObjectCommand.NextMeasurements,"下一页测量","down",dbAction&&branch.Names.Count==200&&branch.Offset<1_000_000)}:[]),
                A(ObjectCommand.SearchMeasurements,"查找测量…","measurement",dbAction),
                A(ObjectCommand.NewQuery,"新建查询标签页","query",dbAction&&CanAddQueryTab(s)),
                A(ObjectCommand.Retention,"查看保留策略","retention",dbAction),
                A(ObjectCommand.ManageRetention,"管理保留策略…","retention",dbAction),
                A(ObjectCommand.ContinuousQueries,"查看连续查询","cq",dbAction&&unscoped),
                A(ObjectCommand.Backfill,"历史数据回填…","backfill",dbAction),
                A(ObjectCommand.ManageSeries,"Series 浏览与管理…","series",dbAction),
                A(ObjectCommand.Write,"数据写入 / LP 导入…","write",dbAction),
                A(ObjectCommand.DropDatabase,"删除数据库…","delete",dbAction&&unscoped&&actualDb,true)
            ];
        return [
            A(ObjectCommand.NewQuery,"新建查询标签页","query",measurementAction&&CanAddQueryTab(s)),
            A(ObjectCommand.QueryRetention,"按保留策略查询…","retention",measurementAction&&CanAddQueryTab(s)),
            A(ObjectCommand.TagKeys,"查看标签键","tag",measurementAction),
            A(ObjectCommand.TagValues,"查看标签值","tag-values",measurementAction),
            A(ObjectCommand.FieldKeys,"查看字段","measurement",measurementAction),
            A(ObjectCommand.Series,"查看 Series","series",measurementAction),
            A(ObjectCommand.ManageSeries,"Series 浏览与管理…","series",measurementAction),
            A(ObjectCommand.DropMeasurement,"删除测量…","delete",measurementAction&&actualMeasurement,true),
            A(ObjectCommand.DropSeries,"删除测量全部 Series…","delete",measurementAction&&actualMeasurement,true)
        ];
    }

    private void InvokeObjectCommand(ObjectTarget t,ObjectCommand command)
    {
        // Revalidate the clicked target at invocation; menu enablement alone is insufficient.
        if(!ObjectActions(t).Any(a=>a.Command==command&&a.Enabled))return;
        if(command==ObjectCommand.Disconnect){CloseSession(t.Session);return;}
        if(command==ObjectCommand.NewQuery){NewQueryTab(t);return;}
        if(command==ObjectCommand.SearchMeasurements){OpenMeasurementSearch(t);return;}
        if(command==ObjectCommand.QueryRetention)
        {
            // Keep the original editor/result intact. This tab will only be filled
            // with qualified SQL once an actual policy has been selected.
            var old=t.Session.Tab;NewQueryTab(t,generate:false);
            if(ReferenceEquals(old,t.Session.Tab))return;
            ShowMetadata(QueryAction.Retention);_rpQueryTarget=t;
            return;
        }
        if(t.Database is{} db&&command is ObjectCommand.Refresh or ObjectCommand.PreviousMeasurements or ObjectCommand.NextMeasurements)
        {
            var page=GetBranch(t.Session,db);
            int offset=command==ObjectCommand.PreviousMeasurements?(page?.Offset??0)-200:
                command==ObjectCommand.NextMeasurements?(page?.Offset??0)+200:0;
            LoadTreeBranch(t.Session,db,offset);return;
        }
        if(!BindObjectTarget(t))return;
        CloseMetadataView();
        switch(command)
        {
            case ObjectCommand.Refresh:
                if(t.Database is null){t.Session.TreeSessionCollapsed=false;StartQuery(QueryAction.Databases);}
                return;
            case ObjectCommand.CreateDatabase:OpenCreateDatabase();return;
            case ObjectCommand.ManageRetention:OpenRetentionManagement();return;
            case ObjectCommand.Retention:
                if(string.IsNullOrWhiteSpace(_queryDatabase.Value)){OpenManagement();_status.Value="请选择数据库后查看该库的保留策略。";return;}
                ShowMetadata(QueryAction.Retention);return;
            case ObjectCommand.Users:OpenServerAccounts();return;
            case ObjectCommand.Running:OpenServerTool(ServerFocus.Running);return;
            case ObjectCommand.Statistics:OpenServerTool(ServerFocus.Statistics);return;
            case ObjectCommand.Diagnostics:OpenServerTool(ServerFocus.Diagnostics);return;
            case ObjectCommand.ContinuousQueries:OpenAdvanced(AdvancedFocus.Cq);return;
            case ObjectCommand.Backfill:OpenAdvanced(AdvancedFocus.Backfill);return;
            case ObjectCommand.ManageSeries:OpenAdvanced(AdvancedFocus.Series,t.Measurement??"");return;
            case ObjectCommand.Write:OpenManagement();OpenWrite();return;
            case ObjectCommand.DropDatabase:
                if(t.Database is null||t.Session.Profile.Database is not null||!_databases.Value.Contains(t.Database))return;
                bool returnDb=!_managementMode.Value;OpenManagement();PrepareManagement(()=>ManagementCommand.DropDatabase(t.Database),returnDb);return;
            case ObjectCommand.DropMeasurement:
            case ObjectCommand.DropSeries:
                if(t.Database is null||t.Measurement is null||GetBranch(t.Session,t.Database) is not {Loaded:true} actual||!actual.Names.Contains(t.Measurement))return;
                bool returnM=!_managementMode.Value;OpenManagement();PrepareManagement(()=>command==ObjectCommand.DropMeasurement?
                    ManagementCommand.DropMeasurement(t.Database,t.Measurement):ManagementCommand.DropMeasurementSeries(t.Database,t.Measurement),returnM);return;
            case ObjectCommand.TagKeys:ShowMetadata(QueryAction.Tags);return;
            case ObjectCommand.TagValues:ShowMetadata(QueryAction.Values);return;
            case ObjectCommand.FieldKeys:ShowMetadata(QueryAction.Fields);return;
            case ObjectCommand.Series:ShowMetadata(QueryAction.Series);return;
        }
    }

    private bool BindObjectTarget(ObjectTarget t)
    {
        if(_busy.Value||_mutating.Value||!_sessions.Value.Contains(t.Session))return false;
        if(!ReferenceEquals(t.Session,_active.Value))
        {
            if(t.Database is not null)return false;
            ActivateSession(t.Session);
        }
        if(!ReferenceEquals(t.Session,_active.Value)||_busy.Value||_mutating.Value)return false;
        if(t.Database is not null)
        {
            if(t.Session.Profile.Database is{} scope&&scope!=t.Database)return false;
            if(t.Measurement is not null&&!(t.Database==_queryDatabase.Value&&t.Measurement==_measurement.Value)&&
                !(GetBranch(t.Session,t.Database) is {Loaded:true} branch&&branch.Names.Contains(t.Measurement)))return false;
            if(t.Database!=_queryDatabase.Value&&!_databases.Value.Contains(t.Database))return false;
            if(_queryDatabase.Value!=t.Database)SetQueryDatabase(t.Database);
            if(_queryDatabase.Value!=t.Database)return false;
        }
        if(t.Measurement is not null)
        {
            if(_measurement.Value!=t.Measurement)SetMeasurement(t.Measurement);
            if(_measurement.Value!=t.Measurement)return false;
        }
        SelectTreeTarget(t);
        return true;
    }

    private void ShowMetadata(QueryAction action)
    {
        ResetManagement();_metadataView.Value=action;_metadataRow.Value=_metadataColumn.Value=0;_metadataCell.Value=null;
        if(IsFullDirectory(action)){StartFullDirectory(action);return;}
        if(action==QueryAction.Values)
        {
            if(_tags.Value is null)StartQuery(QueryAction.Tags);
            else _status.Value=string.IsNullOrEmpty(_tagKey.Value)?"请选择一个标签键查看其值。":"标签值 · "+_tagKey.Value;
        }
        else StartQuery(action);
    }
    private QueryResultPage? MetadataPage(QueryAction kind)=>kind switch
    {QueryAction.Retention=>_retention.Value,QueryAction.Fields=>_fields.Value,QueryAction.Tags=>_tags.Value,
     QueryAction.Values=>_tagValues.Value,QueryAction.Series=>_series.Value,_=>null};
    private static string MetadataTitle(QueryAction kind)=>kind switch
    {QueryAction.Retention=>"保留策略",QueryAction.Fields=>"字段",QueryAction.Tags=>"标签键",QueryAction.Values=>"标签值",QueryAction.Series=>"Series",_=>"元数据"};
    private int MetadataOffset(QueryAction kind)=>kind switch
    {QueryAction.Fields=>_fieldMetaOffset.Value,QueryAction.Tags=>_tagMetaOffset.Value,
     QueryAction.Values=>_valueMetaOffset.Value,QueryAction.Series=>_seriesMetaOffset.Value,_=>0};

    private void NavigateMetadata(QueryAction kind,int offset)
    {
        if(_busy.Value||offset<0||offset>1_000_000||_metadataView.Value is not{} view||
            (view!=kind&&!(view==QueryAction.Values&&kind==QueryAction.Tags)))return;
        _metadataRow.Value=_metadataColumn.Value=0;_metadataCell.Value=null;
        StartQuery(kind,offset);
    }
    private void RefreshMetadata(QueryAction kind)
    {
        if(_busy.Value)return;
        _metadataRow.Value=_metadataColumn.Value=0;_metadataCell.Value=null;
        var actual=kind==QueryAction.Values&&string.IsNullOrEmpty(_tagKey.Value)?QueryAction.Tags:kind;
        StartQuery(actual,MetadataOffset(actual));
    }
    private void ChooseMetadataTag(string key)
    {
        if(_busy.Value||!ColumnValues(_tags.Value,"tagKey").Contains(key))return;
        _metadataRow.Value=_metadataColumn.Value=0;_metadataCell.Value=null;
        if(_tagKey.Value==key)StartQuery(QueryAction.Values);else SetTag(key);
    }
    private void ExportMetadata(QueryAction kind,bool all,QueryExportFormat format)
    {
        if(_busy.Value||_active.Value is not{} session||_metadataView.Value!=kind||MetadataPage(kind) is not{} page)return;
        string db=_queryDatabase.Value,measurement=_measurement.Value,tag=_tagKey.Value;
        var timeout=FullQueryTimeout;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;var provider=Root?.Platform.Files;
        if(dispatcher is null||_exportPicker is null&&provider?.IsSupported!=true){_status.Value="当前平台不支持本地保存位置选择。";return;}
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;_fileOperation.Value=true;
        _status.Value="请选择元数据导出位置…";
        string title=(all?"重新读取全部":"导出当前数据页")+MetadataTitle(kind);
        var chunks=new[]{new QueryStreamChunk(0,kind==QueryAction.Retention?db:measurement,[],false,page)};
        _=ExportUiAsync(session,null,db,null,timeout,format,provider,source,_generation,dispatcher,
            preview:all?null:chunks,metadataSource:all?token=>ReadAllMetadata(session.Client,kind,db,measurement,tag,timeout,token):null,metadataTitle:title);
    }

    private static async IAsyncEnumerable<QueryStreamChunk> ReadAllMetadata(InfluxHttpClient client,QueryAction kind,string db,string measurement,
        string tag,TimeSpan timeout,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);budget.CancelAfter(timeout);
        var ct=budget.Token;
        // Live offset pages are not a transactional snapshot. Refuse duplicate rows
        // or schema changes rather than writing a misleading "complete" export.
        var seen=new HashSet<(string? First,string? Second)>();
        long characters=0;
        string[]? columns=null;
        for(int offset=0;offset<=40_000;offset+=200)
        {
            ct.ThrowIfCancellationRequested();
            var page=kind switch
            {
                QueryAction.Fields=>await client.ListFieldKeysPageAsync(db,measurement,offset,ct).ConfigureAwait(false),
                QueryAction.Tags=>await client.ListTagKeysPageAsync(db,measurement,offset,ct).ConfigureAwait(false),
                QueryAction.Values=>await client.ListTagValuesPageAsync(db,measurement,tag,offset,ct).ConfigureAwait(false),
                QueryAction.Series=>await client.ListMeasurementSeriesPageAsync(db,measurement,offset,ct).ConfigureAwait(false),
                QueryAction.Retention=>await client.ListRetentionPoliciesAsync(db,ct).ConfigureAwait(false),
                _=>throw new InvalidOperationException()
            };
            if(page.RowCount==0){if(offset==0)yield return new(0,measurement,[],false,page);yield break;}
            if(offset==40_000|| (characters+=page.TextLength)>8*1024*1024)throw new InvalidDataException("Metadata export exceeds bounds.");
            columns??=page.Columns.ToArray();
            if(!columns.SequenceEqual(page.Columns,StringComparer.Ordinal))throw new InvalidDataException("Metadata schema changed.");
            if(kind!=QueryAction.Retention)
                for(int row=0;row<page.RowCount;row++)
                    if(!seen.Add((page.GetValue(row,0).Value,(kind is QueryAction.Fields or QueryAction.Values)&&page.Columns.Count>1?page.GetValue(row,1).Value:null)))
                        throw new InvalidDataException("Metadata changed or server repeated a page.");
            yield return new(0,kind==QueryAction.Retention?db:measurement,[],false,page);
            if(kind==QueryAction.Retention||page.RowCount<200)yield break;
        }
    }

    private async Task CopyMetadataCellAsync(MetadataCell selected)
    {
        if(_busy.Value||_metadataView.Value is not{} kind||!ReferenceEquals(MetadataPage(kind),selected.Page)||
            !Equals(_metadataCell.Value,selected))return;
        var raw=selected.Page.GetValue(selected.Row,selected.Column);
        if(raw.Kind==ResultValueKind.Missing){_status.Value="缺失值没有可复制的原始内容。";return;}
        var clipboard=Root?.Platform.Clipboard;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(clipboard?.IsSupported!=true||dispatcher is null){_status.Value="当前平台剪贴板不可用。";return;}
        long generation=_generation;bool ok=false;
        try{ok=await clipboard.SetTextAsync(raw.Kind==ResultValueKind.Null?"NULL":raw.Value??"").ConfigureAwait(false);}catch{}
        try{dispatcher.Post(()=>{if(generation==_generation&&Equals(_metadataCell.Value,selected))_status.Value=ok?"已复制元数据原始值。":"复制失败。";});}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }
    private string? SelectedRetentionQuery(MetadataCell? selected)
    {
        if(_rpQueryTarget is not{} target||selected is null||_metadataView.Value!=QueryAction.Retention||
            !ReferenceEquals(target.Session,_active.Value)||target.Database!=_queryDatabase.Value||
            target.Measurement!=_measurement.Value||target.Measurement is null||
            !ReferenceEquals(selected.Page,_retention.Value))return null;
        int column=Array.IndexOf(selected.Page.Columns.ToArray(),"name");
        if(column<0)return null;
        var value=selected.Page.GetValue(selected.Row,column);
        if(value.Kind!=ResultValueKind.String||value.Value is null)return null;
        try{return RetentionQuery.Create(value.Value,target.Measurement);}catch(ArgumentException){return null;}
    }

    private void UseSelectedRetention(MetadataCell? selected,bool execute)
    {
        if(_busy.Value||SelectedRetentionQuery(selected) is not{} sql)return;
        CloseMetadataView();SetSql(sql);
        if(execute)StartStreamQuery();
        else _status.Value="已生成指定 RP 的 SELECT，尚未执行。";
    }

    private Node BuildMetadataResult(QueryAction kind)
    {
        if(IsFullDirectory(kind))return BuildFullDirectoryResult(kind);
        var page=MetadataPage(kind);bool busy=_busy.Value;
        var content=new List<Node>();
        if(kind==QueryAction.Values)
        {
            var keyActions=ColumnValues(_tags.Value,"tagKey").Distinct(StringComparer.Ordinal).Take(200).Select(key=>(Node)
                MenuAction("tag-"+key,key,()=>ChooseMetadataTag(key),!busy)).ToArray();
            content.Add(new Div{Class="work-toolbar",Children=[
                new Text("标签键"),Menu("metadata-tag-select",string.IsNullOrEmpty(_tagKey.Value)?"选择标签键":_tagKey.Value,!busy&&keyActions.Length>0,keyActions),
                ActionButton("metadata-tag-prev","‹ 键页",()=>NavigateMetadata(QueryAction.Tags,_tagMetaOffset.Value-200),!busy&&_tagMetaOffset.Value>0),
                ActionButton("metadata-tag-next","键页 ›",()=>NavigateMetadata(QueryAction.Tags,_tagMetaOffset.Value+200),!busy&&_tags.Value?.RowCount==200&&_tagMetaOffset.Value<1_000_000),
                new Text($"键页 {_tagMetaOffset.Value/200+1}"){Class="note"}
            ]});
        }
        int rowCount=page?.RowCount??0,columns=page?.Columns.Count??0;
        int offset=MetadataOffset(kind);
        var selected=_metadataCell.Value is{} cell&&ReferenceEquals(cell.Page,page)?cell:null;
        if(kind==QueryAction.Retention&&_rpQueryTarget is not null)
        {
            bool available=!busy&&SelectedRetentionQuery(selected) is not null;
            content.Add(new Div{Class="work-toolbar",Children=[
                new Text(selected is not null&&!available&&!busy?"当前 RP 或测量名称含不受支持的字符。":"测量："+_measurement.Value+" · 选择保留策略所在行"){Class="note"},
                ActionButton("rp-generate","生成 SELECT",()=>UseSelectedRetention(selected,false),available),
                ActionButton("rp-run","查询最新数据",()=>UseSelectedRetention(selected,true),available,true)
            ]});
        }
        const int rowWindow=25,colWindow=6;
        int firstRow=Math.Min(_metadataRow.Value,Math.Max(0,(rowCount-1)/rowWindow*rowWindow));
        int firstCol=Math.Min(_metadataColumn.Value,Math.Max(0,(columns-1)/colWindow*colWindow));
        content.Add(new Div{Class="work-toolbar",Children=[
            ActionButton("metadata-refresh","刷新",()=>RefreshMetadata(kind),!busy),
            ActionButton("metadata-prev-page","‹ 数据页",()=>NavigateMetadata(kind,offset-200),kind!=QueryAction.Retention&&!busy&&offset>0),
            ActionButton("metadata-next-page","数据页 ›",()=>NavigateMetadata(kind,offset+200),kind!=QueryAction.Retention&&!busy&&rowCount==200&&offset<1_000_000),
            ActionButton("metadata-prev-row","‹ 行",()=>_metadataRow.Value=Math.Max(0,firstRow-rowWindow),firstRow>0&&!busy),
            ActionButton("metadata-next-row","行 ›",()=>_metadataRow.Value=firstRow+rowWindow,firstRow+rowWindow<rowCount&&!busy),
            ActionButton("metadata-prev-col","‹ 列",()=>_metadataColumn.Value=Math.Max(0,firstCol-colWindow),firstCol>0&&!busy),
            ActionButton("metadata-next-col","列 ›",()=>_metadataColumn.Value=firstCol+colWindow,firstCol+colWindow<columns&&!busy),
            new Text(rowCount==0?$"偏移 {offset} · 0 行":$"{offset+firstRow+1}–{offset+Math.Min(firstRow+rowWindow,rowCount)} · 本页 {rowCount} 行"){Class="note"},
            ActionButton("metadata-copy","复制原始值",()=>{if(selected is not null)_=CopyMetadataCellAsync(selected);},selected is not null&&!busy),
            Menu("metadata-export-menu","导出",page is not null&&!busy,
                MenuAction("metadata-export-page","当前数据页 CSV…",()=>ExportMetadata(kind,false,QueryExportFormat.CsvWide)),
                MenuAction("metadata-export-all","重新读取全部 CSV（最多 4 万行）…",()=>ExportMetadata(kind,true,QueryExportFormat.CsvWide)),
                MenuAction("metadata-export-json","重新读取全部 JSON（最多 4 万行）…",()=>ExportMetadata(kind,true,QueryExportFormat.Json)))
        ]});
        var rows=new List<Node>();
        if(page is not null&&columns>0)
        {
            var head=new List<Node>{new Text("#"){Class="grid-index"}};
            int endC=Math.Min(firstCol+colWindow,columns);
            var widths=Enumerable.Range(firstCol,endC-firstCol).ToDictionary(c=>c,c=>MetadataColumnStyle(page,c));
            for(int c=firstCol;c<endC;c++)
                head.Add(new Text(page.Columns[c]){Class="grid-header metadata-cell",Style=widths[c]});
            rows.Add(new Div{Class="grid-line column-head",Children=[..head]});
            for(int r=firstRow;r<Math.Min(firstRow+rowWindow,rowCount);r++)
            {
                var cells=new List<Node>{new Text((offset+r+1).ToString()){Class="grid-index"}};
                for(int c=firstCol;c<endC;c++)
                {
                    var address=new MetadataCell(page,r,c);bool marked=Equals(selected,address);
                    var button=ActionButton($"metadata-cell-{r}-{c}",page.GetValue(r,c).DisplayText(130),()=>_metadataCell.Value=address,!busy,marked);
                    button.Class=marked?"grid-cell metadata-cell grid-selected":"grid-cell metadata-cell";button.Style=widths[c];
                    cells.Add(button);
                }
                rows.Add(new Div{Class=r%2==0?"grid-line data-row":"grid-line data-row alt-row",Children=[..cells]});
            }
        }
        if(rowCount==0)rows.Add(new Text(busy?"正在加载…":kind==QueryAction.Values&&string.IsNullOrEmpty(_tagKey.Value)?"请先选择标签键。":"没有已读取的元数据。"){Class="empty-result"});
        content.Add(new Div{Id="metadata-grid",Class="grid-window result-grid",Children=[..rows]});
        content.Add(new Text(selected is null?"选择元数据单元格可复制原始值。":
            $"{selected.Page.Columns[selected.Column]}：{selected.Page.GetValue(selected.Row,selected.Column).DisplayText(500)}"){Class="result-detail"});
        return new Div{Id="result-pane",Class="result-pane",Children=[
            new Div{Class="pane-heading",Children=[
                new Text(MetadataTitle(kind)){Class="pane-title"},
                new Text((_queryDatabase.Value??"")+(kind==QueryAction.Retention?"":" / "+_measurement.Value)+" · 只读元数据"){Class="note"},
                ActionButton("metadata-back","返回查询结果",CloseMetadataView,!busy,true)
            ]},
            ..content
        ]};
    }
    private static string MetadataColumnStyle(QueryResultPage page,int c)
    {
        int Width(string value)=>value.Take(75).Sum(ch=>ch>127?14:8)+28;
        int px=Width(page.Columns[c]);
        for(int r=0;r<Math.Min(page.RowCount,24);r++)px=Math.Max(px,Width(page.GetValue(r,c).DisplayText(75)));
        return "width:"+Math.Clamp(px,115,480).ToString(System.Globalization.CultureInfo.InvariantCulture)+"px;";
    }
}
