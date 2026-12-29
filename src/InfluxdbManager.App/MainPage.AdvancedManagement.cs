using System.Globalization;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private sealed record FilterDraft(string Key="",string Value="",string Key2="",string Value2="");
    private sealed record RollupFieldDraft(string Field="",string Output="",RollupAggregate Aggregate=RollupAggregate.Mean);
    private sealed record RollupDraft(string SourceRp="autogen",string Source="",string Field="",
        string TargetRp="autogen",string Target="",string OutputField="value",string Bucket="60",
        RollupAggregate Aggregate=RollupAggregate.Mean,string Name="",string Every="",string For="",
        string Start="",string End="",IReadOnlyList<RollupFieldDraft>? Extra=null);
    private sealed record PreparedBackfill(ManagementCommand Command,IReadOnlyList<QueryStreamChunk> Preview);
    private enum AdvancedFocus { Series,Cq,Backfill }
    private readonly State<AdvancedFocus> _advancedFocus=new(AdvancedFocus.Series);
    private readonly State<bool> _advancedMode=new(false);
    private readonly State<FilterDraft> _filterDraft=new(new());
    private readonly State<RollupDraft> _rollupDraft=new(new());
    private readonly State<SeriesSelection?> _seriesTarget=new((SeriesSelection?)null);
    private readonly State<InfluxHttpClient.SeriesBrowseWindow?> _filteredSeries=new((InfluxHttpClient.SeriesBrowseWindow?)null);
    private readonly State<string?> _selectedSeriesKey=new((string?)null);
    private readonly State<string> _seriesMeasurement=new("");
    private readonly State<int> _seriesOffset=new(0);
    private readonly State<bool> _databaseSeries=new(false);
    private readonly State<string> _cqFilter=new("");
    private readonly State<IReadOnlyList<ContinuousQueryInfo>> _continuousQueries=new(Array.Empty<ContinuousQueryInfo>());
    private readonly State<ContinuousQueryInfo?> _chosenCq=new((ContinuousQueryInfo?)null);
    private readonly State<PreparedBackfill?> _preparedBackfill=new((PreparedBackfill?)null);

    private string AdvancedDialogTitle()=>_advancedFocus.Value switch
    {
        AdvancedFocus.Cq=>"连续查询（CQ）",
        AdvancedFocus.Backfill=>"历史数据回填",
        _=>"Series 浏览与管理"
    };
    private void OpenAdvanced(AdvancedFocus focus,string? measurementTarget=null)
    {
        if(_busy.Value||_active.Value is null||string.IsNullOrWhiteSpace(_queryDatabase.Value))return;
        if(focus==AdvancedFocus.Cq&&_active.Value.Profile.Database is not null)return;
        OpenManagement();_advancedMode.Value=true;_advancedFocus.Value=focus;
        if(focus==AdvancedFocus.Cq)LoadCqs();
        else if(focus==AdvancedFocus.Series){_seriesMeasurement.Value=measurementTarget??_measurement.Value;_status.Value="选择标签筛选或浏览当前库 Series。";}
        else _status.Value="填写源/目标及时间范围，先只读预览再确认回填。";
    }
    private void ClearAdvancedResults()
    {
        _dialogCqScroll.JumpTo(0,0);_dialogSeriesScroll.JumpTo(0,0);_seriesTarget.Value=null; _filteredSeries.Value=null; _seriesOffset.Value=0;_databaseSeries.Value=false;
        _selectedSeriesKey.Value=null;
        _continuousQueries.Value=[]; _chosenCq.Value=null; _preparedBackfill.Value=null;_cqFilter.Value="";
    }
    private void ResetAdvanced()
    {
        ClearAdvancedResults();_filterDraft.Value=new();_seriesMeasurement.Value="";_rollupDraft.Value=new();_advancedFocus.Value=AdvancedFocus.Series;
    }
    private void EditFilter(Func<FilterDraft,FilterDraft> edit)
    {
        if(_busy.Value)return;
        _filterDraft.Value=edit(_filterDraft.Value);ClearSeriesWindow();
    }
    private void ClearSeriesWindow()
    {
        _dialogSeriesScroll.JumpTo(0,0);_seriesTarget.Value=null;_filteredSeries.Value=null;_seriesOffset.Value=0;_databaseSeries.Value=false;
        _selectedSeriesKey.Value=null;_pendingManagement.Value=null;
    }
    private void EditSeriesMeasurement(string value)
    {
        if(_busy.Value)return;
        _seriesMeasurement.Value=value;ClearSeriesWindow();
    }
    private void EditRollup(Func<RollupDraft,RollupDraft> edit)
    {
        if(_busy.Value)return;
        _rollupDraft.Value=edit(_rollupDraft.Value);_preparedBackfill.Value=null;_pendingManagement.Value=null;
    }
    private SeriesSelection BuildSelection()
    {
        var f=_filterDraft.Value;var tags=new List<SeriesTagEquals>();
        if(f.Key.Length>0||f.Value.Length>0)tags.Add(new(f.Key,f.Value));
        if(f.Key2.Length>0||f.Value2.Length>0)tags.Add(new(f.Key2,f.Value2));
        return new(_queryDatabase.Value,_seriesMeasurement.Value,tags);
    }
    private static int Positive(string value) => int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:-1;
    private static int OptionalSeconds(string value)=>value.Length==0?0:Positive(value);
    private RollupDefinition BuildRollup()
    {
        var d=_rollupDraft.Value;
        var fields=new[]{new RollupField(d.Field,d.OutputField,d.Aggregate)}.Concat((d.Extra??[]).Select(f=>new RollupField(f.Field,f.Output,f.Aggregate)));
        return new(_queryDatabase.Value,d.SourceRp,d.Source,d.TargetRp,d.Target,Positive(d.Bucket),fields);
    }
    private void AddRollupField()
    {
        if((_rollupDraft.Value.Extra?.Count??0)<RollupDefinition.MaxFields-1)
            EditRollup(d=>d with{Extra=[..(d.Extra??[]),new RollupFieldDraft()]});
    }
    private void EditRollupField(int index,Func<RollupFieldDraft,RollupFieldDraft> edit)
    {
        EditRollup(d=>
        {
            var fields=(d.Extra??[]).ToArray();
            if((uint)index>=(uint)fields.Length)return d;
            fields[index]=edit(fields[index]);return d with{Extra=fields};
        });
    }
    private void RemoveRollupField(int index)=>EditRollup(d=>d with{Extra=(d.Extra??[]).Where((_,i)=>i!=index).ToArray()});

    private void UseCqForBackfill(ContinuousQueryInfo selected)
    {
        if(_busy.Value||_chosenCq.Value!=selected||selected.Database!=_queryDatabase.Value||
            !StoredRollupParser.TryParse(selected,out var rollup))
        {
            _status.Value="此 CQ 不属于可安全转换的聚合子集，未修改表单或执行 SQL。";return;
        }
        var first=rollup.Fields[0];
        // Reset the date range and all CQ-specific creation settings. Copy only
        // the typed aggregate definition, never raw executable server text.
        var draft=new RollupDraft(rollup.SourcePolicy,rollup.SourceMeasurement,first.Field,
            rollup.TargetPolicy,rollup.TargetMeasurement,first.TargetField,
            rollup.BucketSeconds.ToString(CultureInfo.InvariantCulture),first.Aggregate,
            Extra:rollup.Fields.Skip(1).Select(f=>new RollupFieldDraft(f.Field,f.TargetField,f.Aggregate)).ToArray());
        OpenAdvanced(AdvancedFocus.Backfill);_rollupDraft.Value=draft;
        _status.Value="已采用所选 CQ 聚合定义；请设置历史 UTC 时间范围并重新预览。尚未写入。";
    }

    private static DateTimeOffset Utc(string value)
    {
        if(!DateTimeOffset.TryParseExact(value,"yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var result))throw new ArgumentException("Expected UTC ISO.");
        return result;
    }

    private void LoadAdvancedSeries(int offset)
    {
        if(_busy.Value)return;
        try
        {
            var selection=BuildSelection();
            _dialogSeriesScroll.JumpTo(0,0);_seriesTarget.Value=null;_filteredSeries.Value=null;_selectedSeriesKey.Value=null;
            BeginAdvancedLoad(async(client,token)=>
            {
                var page=await client.BrowseSeriesAsync(selection.Database,selection,offset,token).ConfigureAwait(false);
                return () =>
                {
                    _seriesTarget.Value=selection;_filteredSeries.Value=page;_seriesOffset.Value=offset;_databaseSeries.Value=false;
                    _status.Value=$"Series 匹配结果：{page.Keys.Count} 项；偏移 {offset}。";
                };
            });
        }
        catch(ArgumentException){_status.Value="请输入有效测量名称；标签条件可留空，填写时必须同时提供键和值（仅支持安全字面值等号）。";}
    }

    private void LoadDatabaseSeries(int offset)
    {
        if(_busy.Value)return;
        string db=_queryDatabase.Value;
        _dialogSeriesScroll.JumpTo(0,0);_seriesTarget.Value=null;_filteredSeries.Value=null;_selectedSeriesKey.Value=null;
        BeginAdvancedLoad(async(client,token)=>
        {
            var page=await client.BrowseSeriesAsync(db,null,offset,token).ConfigureAwait(false);
            return ()=>
            {
                _databaseSeries.Value=true;_filteredSeries.Value=page;_seriesOffset.Value=offset;
                _status.Value=$"库级 Series（只读）：{page.Keys.Count} 项；偏移 {offset}。";
            };
        });
    }

    private static bool CanContinueSeries(InfluxHttpClient.SeriesBrowseWindow? page)=>
        page is {HasMore:true}&&page.Keys.Count>0&&(long)page.Offset+page.Keys.Count<=InfluxHttpClient.SeriesBrowseMaxOffset;
    private void NavigateSeries(int offset)
    {
        if(_busy.Value||_filteredSeries.Value is not{} page)return;
        if(offset==0&&page.Offset==0||offset!=0&&(!CanContinueSeries(page)||offset!=page.Offset+page.Keys.Count))return;
        if(_databaseSeries.Value)LoadDatabaseSeries(offset);else LoadAdvancedSeries(offset);
    }

    private SeriesKey? SelectedSeriesKey(InfluxHttpClient.SeriesBrowseWindow? page)
    {
        if(page is null||_seriesTarget.Value is not{} target||_selectedSeriesKey.Value is not{} key||
            !page.Keys.Contains(key,StringComparer.Ordinal)||!SeriesKey.TryParse(key,out var parsed)||
            parsed!.Measurement!=target.Measurement)return null;
        return parsed;
    }

    private Node BuildVirtualSeries(InfluxHttpClient.SeriesBrowseWindow page)
    {
        const int rowHeight=28;
        int start=Math.Clamp((int)Math.Floor(_dialogSeriesScroll.ReactiveOffsetY/rowHeight),0,Math.Max(0,page.Keys.Count-1));
        int visible=Math.Clamp((int)Math.Ceiling(_dialogSeriesScroll.ViewportSize.Height/rowHeight)+6,20,80);
        int end=Math.Min(page.Keys.Count,start+visible);
        // Only an explicitly filtered measurement page can become a deletion target;
        // database-wide browsing stays read-only.
        bool selectable=_seriesTarget.Value is not null;
        var rows=new List<Node>();
        AddRowSpacer(rows,start);
        for(int i=start;i<end;i++)
        {
            string key=page.Keys[i];
            string label=(page.Offset+i+1).ToString(CultureInfo.InvariantCulture)+"   "+new ResultValue(ResultValueKind.String,key).DisplayText(2048);
            if(selectable)
            {
                bool chosen=StringComparer.Ordinal.Equals(_selectedSeriesKey.Value,key);
                var row=ActionButton("series-virtual-row-"+i,label,()=>{if(!_busy.Value&&ReferenceEquals(_filteredSeries.Value,page))_selectedSeriesKey.Value=key;},!_busy.Value,chosen);
                row.Class="series-virtual-row series-virtual-row-selectable";row.AriaLabel=key;
                rows.Add(row);
            }
            else rows.Add(new Div{Id="series-virtual-row-"+i,Class="series-virtual-row",Children=[new Text(label)]});
        }
        AddRowSpacer(rows,page.Keys.Count-end);
        if(page.Keys.Count==0)rows.Add(new Text("未找到匹配 Series"){Class="note"});
        return DialogScroll(new Div{Id="series-virtual-list",Class="series-virtual-list",Children=[..rows]},_dialogSeriesScroll,
            "series-list-scrollbar",Math.Clamp(page.Keys.Count*rowHeight+2,60,140));
    }

    private void LoadCqs()
    {
        if(_busy.Value)return;
        var db=_queryDatabase.Value;
        _continuousQueries.Value=[];_chosenCq.Value=null;
        BeginAdvancedLoad(async(client,token)=>
        {
            var list=await client.ListContinuousQueriesAsync(db,token).ConfigureAwait(false);
            return ()=>{_continuousQueries.Value=list;_status.Value=$"连续查询：{list.Count} 项。";};
        });
    }

    private void PreviewBackfill()
    {
        if(_busy.Value)return;
        _preparedBackfill.Value=null;
        try
        {
            var rollup=BuildRollup();var d=_rollupDraft.Value;
            var start=Utc(d.Start);var end=Utc(d.End);
            var command=ManagementCommand.Backfill(rollup,start,end);
            BeginAdvancedLoad(async(client,token)=>
            {
                var preview=await client.PreviewRollupAsync(rollup,start,end,token).ConfigureAwait(false);
                return ()=>
                {
                    _preparedBackfill.Value=new(command,preview);
                    _status.Value=$"只读回填预览：{preview.Sum(c=>c.Page.RowCount)} 行（最多 10 Series × 20 行样本，非完整计数）。";
                };
            });
        }
        catch(Exception ex) when(ex is ArgumentException or OverflowException)
        {_status.Value="回填参数无效：检查字段名称及唯一目标别名、UTC ISO 时间、完整时间桶（最多 31 天/10000 桶）和不同的源/目标。";}
    }

    private void BeginAdvancedLoad(Func<InfluxHttpClient,CancellationToken,Task<Action>> load)
    {
        if(_busy.Value||_active.Value is not{} session)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(dispatcher is null)return;
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;
        _busy.Value=true;_status.Value="正在读取只读元数据/预览…";
        _=RunAdvancedLoad(session,source,_generation,dispatcher,load);
    }
    private async Task RunAdvancedLoad(WorkspaceSession session,CancellationTokenSource source,long generation,IDispatcher dispatcher,
        Func<InfluxHttpClient,CancellationToken,Task<Action>> load)
    {
        Action publish;
        try{publish=await load(session.Client,source.Token).ConfigureAwait(false);}
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.HttpStatus&&(int?)ex.StatusCode is 401 or 403)
        {publish=()=>Fail("认证失败或没有读取权限；未发送写入。");}
        catch(InfluxClientException ex) when(ex.Failure==InfluxFailure.Unsupported)
        {publish=()=>Fail("当前后端不支持该操作，或预览未返回全部聚合字段；未发送写入。");}
        catch(OperationCanceledException) when(source.IsCancellationRequested)
        {publish=()=>_status.Value="已取消读取；没有执行写入。";}
        catch(Exception ex) when(ex is InfluxClientException or ArgumentException or InvalidOperationException or OperationCanceledException)
        {publish=()=>Fail("读取失败、权限不足或服务器不支持；没有执行写入。");}
        catch{publish=()=>Fail("读取失败；没有执行写入。");}
        finally{source.Dispose();}
        try{dispatcher.Post(()=>
        {
            if(generation!=_generation||!ReferenceEquals(_active.Value,session))return;
            _busy.Value=false;_request=null;publish();
        });}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }
    private async Task CopyCqAsync(ContinuousQueryInfo selected)
    {
        var clipboard=Root?.Platform.Clipboard;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(clipboard?.IsSupported!=true||dispatcher is null){_status.Value="剪贴板不可用。";return;}
        long generation=_generation;bool success=false;
        try{success=await clipboard.SetTextAsync(selected.Query).ConfigureAwait(false);}catch{}
        try{dispatcher.Post(()=>{if(generation==_generation&&ReferenceEquals(_chosenCq.Value,selected))
            _status.Value=success?"已复制完整 CQ 定义。":"复制 CQ 定义失败。";});}
        catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }
    private Node BuildAdvancedManagementPanel()
    {
        bool enabled=!_busy.Value;
        bool dbSelected=!string.IsNullOrWhiteSpace(_queryDatabase.Value);
        bool measurement=dbSelected&&_measurements.Value.Contains(_measurement.Value);
        bool cqAllowed=dbSelected&&_active.Value?.Profile.Database is null;
        var f=_filterDraft.Value;var d=_rollupDraft.Value;
        var items=new List<Node>{
            new Text("当前库："+_queryDatabase.Value+(_advancedFocus.Value==AdvancedFocus.Series?"":" · 当前测量："+_measurement.Value)){Class="note"},
            new Div{Class="status"+(_status.Failed.Value?" status-error":""),Children=[new Text(_status.Value)]}
        };
        if(_advancedFocus.Value!=AdvancedFocus.Series)
            items.Add(new Div{Class="row",Children=[ActionButton("advanced-measurements","刷新测量",()=>LoadMeasurementPage(0),enabled&&dbSelected)]});
        int commonCount=items.Count;
        if(_advancedFocus.Value==AdvancedFocus.Series)
        {
            items.AddRange([
                new Text("Series 标签筛选"){Class="section"},
                new Text("测量名称可直接输入；最多两个 AND 标签条件。不填标签仅浏览测量。删除匹配 Series 会跨 RP，必须有标签条件。也可选择一行按标签条件删除；若匹配多条 Series 则拒绝。"){Class="note"},
                Field("测量名称（筛选目标）","series-measurement",_seriesMeasurement.Value,EditSeriesMeasurement,enabled&&dbSelected),
                new Div{Class="series-filter-pair",Children=[
                    Field("Tag Key 1","series-key",f.Key,v=>EditFilter(x=>x with{Key=v}),enabled&&dbSelected),
                    Field("Tag Value 1","series-value",f.Value,v=>EditFilter(x=>x with{Value=v}),enabled&&dbSelected)]},
                new Div{Class="series-filter-pair",Children=[
                    Field("Tag Key 2（可选）","series-key2",f.Key2,v=>EditFilter(x=>x with{Key2=v}),enabled&&dbSelected),
                    Field("Tag Value 2（可选）","series-value2",f.Value2,v=>EditFilter(x=>x with{Value2=v}),enabled&&dbSelected)]},
                new Div{Class="row",Children=[
                    ActionButton("series-filter","查询 Series",()=>LoadAdvancedSeries(0),enabled&&dbSelected&&!string.IsNullOrWhiteSpace(_seriesMeasurement.Value)),
                    ActionButton("series-db","库级浏览（只读）",()=>LoadDatabaseSeries(0),enabled&&dbSelected),
                    ..(_filteredSeries.Value is{Offset:>0}?[ActionButton("series-prev","返回首段",()=>NavigateSeries(0),enabled)]:Array.Empty<Node>()),
                    ..(CanContinueSeries(_filteredSeries.Value)&&_filteredSeries.Value is{} more?[ActionButton("series-next","加载后续记录",()=>NavigateSeries(more.Offset+more.Keys.Count),enabled)]:Array.Empty<Node>()),
                    ActionButton("series-drop-filtered","删除所有匹配 Series",()=>{if(_seriesTarget.Value is{} s)PrepareManagement(()=>ManagementCommand.DropFilteredSeries(s));},
                        enabled&&_seriesTarget.Value?.Tags.Count>0&&_filteredSeries.Value?.Keys.Count>0,danger:true),
                    ActionButton("series-drop-key","删除所选 Series",()=>{if(SelectedSeriesKey(_filteredSeries.Value) is{Tags.Count:>0}&&_selectedSeriesKey.Value is{} key)
                        PrepareManagement(()=>ManagementCommand.DropSelectedSeries(_queryDatabase.Value,key));},
                        enabled&&SelectedSeriesKey(_filteredSeries.Value) is{ Tags.Count:>0 },danger:true)
                ]}
            ]);
            if(_filteredSeries.Value is{} page)
            {
                string position=page.Offset>0?$"（偏移 {page.Offset:N0}）":"";
                string suffix=CanContinueSeries(page)?"；达到窗口/内存上限，可加载后续记录。":
                    page.HasMore?"；已达偏移安全上限，未能确认全部记录。": "。";
                items.Add(new Text($"已载入 {page.Keys.Count:N0} 项{position}{suffix}"){Class="note"});
                if(_selectedSeriesKey.Value is{} selectedKey)
                {
                    var exact=SelectedSeriesKey(page);
                    items.Add(new Text(exact is null?"所选 Series 含当前不支持安全删除的字符，或不属于当前测量的筛选目标；请使用标签条件删除。":
                        exact.Tags.Count==0?"所选 Series 没有标签，无法按完整键单独删除；如需清除请使用「删除测量全部 Series」。":
                        "已选择："+new ResultValue(ResultValueKind.String,selectedKey).DisplayText(512)){Class="note"});
                }
                items.Add(BuildVirtualSeries(page));
            }
            return new Div{Class="panel",Children=[..items]};
        }
        int cqStart=items.Count;
        items.AddRange([
            new Text(cqAllowed?"当前库 CQ；查看定义预览，可复制完整原文。":"限定库连接不读取全服务器 CQ 列表，请使用非限定连接管理 CQ。"){Class="note"},
            ActionButton("cq-load","刷新 CQ",LoadCqs,enabled&&cqAllowed),
            Field("筛选 CQ 名称","cq-filter",_cqFilter.Value,v=>{_cqFilter.Value=v;_chosenCq.Value=null;},enabled&&cqAllowed)
        ]);
        var matchedCqs=_continuousQueries.Value.Where(c=>c.Name.Contains(_cqFilter.Value,StringComparison.OrdinalIgnoreCase)).Take(201).ToArray();
        if(matchedCqs.Length>200)items.Add(new Text("仅显示前 200 个匹配 CQ，请继续筛选。"){Class="note"});
        if(matchedCqs.Length>0)items.Add(DialogScroll(new Div{Class="database-list",Children=[..matchedCqs.Take(200)
            .Select(cq=>(Node)ActionButton("cq-"+cq.Name,cq.Name,()=>_chosenCq.Value=cq,enabled,_chosenCq.Value==cq))]},_dialogCqScroll,"cq-list-scrollbar",Math.Clamp(matchedCqs.Length*34+16,60,180)));
        if(_chosenCq.Value is{} selected)
        {
            items.Add(new Text(new ResultValue(ResultValueKind.String,selected.Query).DisplayText(8192)){Class="status"});
            items.Add(ActionButton("cq-copy","复制完整 CQ 定义",()=>_=CopyCqAsync(selected),enabled));
            items.Add(new Text($"Every={selected.Every??"服务器默认"} · For={selected.For??"服务器默认"} · Last={selected.LastRun??"未提供"}"){Class="note"});
            bool reusable=StoredRollupParser.TryParse(selected,out _);
            items.Add(ActionButton("cq-use-backfill","按此 CQ 历史回填…",()=>UseCqForBackfill(selected),enabled&&cqAllowed&&reusable));
            if(!reusable)items.Add(new Text("此定义不属于受支持的聚合回填子集；可复制原定义，不自动执行原 SQL。"){Class="note"});
            items.Add(ActionButton("cq-drop","删除所选 CQ",()=>PrepareManagement(()=>ManagementCommand.DropContinuousQuery(selected.Database,selected.Name)),enabled&&cqAllowed,danger:true));
        }
        int rollupStart=items.Count;
        items.AddRange([
            new Text("聚合定义（CQ 与回填共用）"){Class="section"},
            new Text("同库、明确源/目标 RP，保留全部 Tags。源/目标 RP 与测量组合不能完全相同。最多 8 个聚合字段，目标 Field 名称不得重复。"){Class="note"},
            Field("源保留策略","rollup-source-rp",d.SourceRp,v=>EditRollup(x=>x with{SourceRp=v}),enabled&&dbSelected),
            Field("源测量","rollup-source",d.Source,v=>EditRollup(x=>x with{Source=v}),enabled&&dbSelected),
            ActionButton("rollup-use-measurement","采用左侧测量",()=>EditRollup(x=>x with{Source=_measurement.Value}),enabled&&measurement),
            Field("源 Field 1","rollup-field",d.Field,v=>EditRollup(x=>x with{Field=v}),enabled&&dbSelected),
            Field("目标保留策略","rollup-target-rp",d.TargetRp,v=>EditRollup(x=>x with{TargetRp=v}),enabled&&dbSelected),
            Field("目标测量","rollup-target",d.Target,v=>EditRollup(x=>x with{Target=v}),enabled&&dbSelected),
            Field("目标 Field 1","rollup-output",d.OutputField,v=>EditRollup(x=>x with{OutputField=v}),enabled&&dbSelected),
            Field("聚合时间桶（秒）","rollup-bucket",d.Bucket,v=>EditRollup(x=>x with{Bucket=v}),enabled&&dbSelected),
            new Div{Class="row",Children=[..Enum.GetValues<RollupAggregate>().Select(a=>(Node)ActionButton("rollup-agg-"+a,a.ToString(),()=>EditRollup(x=>x with{Aggregate=a}),enabled&&dbSelected,d.Aggregate==a))]},
        ]);
        var extra=d.Extra??[];
        for(int i=0;i<extra.Count;i++)
        {
            int index=i;var field=extra[i];
            items.Add(new Div{Class="row",Children=[
                new Text($"聚合字段 {i+2}"){Class="section"},
                Menu("rollup-aggregate-"+i,field.Aggregate.ToString(),enabled&&dbSelected,
                    Enum.GetValues<RollupAggregate>().Select(a=>(Node)MenuAction($"rollup-extra-agg-{index}-{a}",a.ToString(),()=>EditRollupField(index,f=>f with{Aggregate=a}))).ToArray()),
                ActionButton("rollup-field-remove-"+i,"移除",()=>RemoveRollupField(index),enabled&&dbSelected)
            ]});
            items.Add(Field("源 Field","rollup-extra-field-"+i,field.Field,v=>EditRollupField(index,f=>f with{Field=v}),enabled&&dbSelected));
            items.Add(Field("目标 Field","rollup-extra-output-"+i,field.Output,v=>EditRollupField(index,f=>f with{Output=v}),enabled&&dbSelected));
        }
        items.Add(ActionButton("rollup-field-add",$"＋ 添加聚合字段（{extra.Count+1}/{RollupDefinition.MaxFields}）",AddRollupField,enabled&&dbSelected&&extra.Count<RollupDefinition.MaxFields-1));
        int cqFormStart=items.Count;
        items.AddRange([
            Field("CQ 名称","cq-name",d.Name,v=>EditRollup(x=>x with{Name=v}),enabled&&cqAllowed),
            Field("RESAMPLE EVERY 秒（可空）","cq-every",d.Every,v=>EditRollup(x=>x with{Every=v}),enabled&&cqAllowed),
            Field("RESAMPLE FOR 秒（可空）","cq-for",d.For,v=>EditRollup(x=>x with{For=v}),enabled&&cqAllowed),
            ActionButton("cq-create","创建连续查询",()=>PrepareManagement(()=>ManagementCommand.CreateContinuousQuery(d.Name,BuildRollup(),OptionalSeconds(d.Every),OptionalSeconds(d.For))),enabled&&cqAllowed),
        ]);
        int backfillStart=items.Count;
        items.AddRange([
            new Text("回填时间范围"){Class="section"},
            new Text("UTC 开始含、截止不含；只允许完整对齐桶，最多 31 天 / 10000 桶，写入前必须预览。目标相同时间/Tag/Field 可能覆盖。"){Class="note"},
            Field("开始 UTC（例如 2026-12-01T00:00:00Z）","backfill-start",d.Start,v=>EditRollup(x=>x with{Start=v}),enabled&&dbSelected),
            Field("截止 UTC","backfill-end",d.End,v=>EditRollup(x=>x with{End=v}),enabled&&dbSelected),
            new Div{Class="row",Children=[
                ActionButton("backfill-preview","只读预览",PreviewBackfill,enabled&&dbSelected),
                ActionButton("backfill-execute","确认历史回填",()=>{if(_preparedBackfill.Value is{} p)PrepareManagement(()=>p.Command);},
                    enabled&&_preparedBackfill.Value?.Preview.Sum(c=>c.Page.RowCount)>0)
            ]}
        ]);
        if(_preparedBackfill.Value is{} preview)
        {
            foreach(var chunk in preview.Preview.Take(10))
            {
                items.Add(new Text((chunk.SeriesName??"")+" · "+string.Join(", ",chunk.Tags.Select(t=>t.Key+"="+t.Value))){Class="note"});
                for(int r=0;r<Math.Min(3,chunk.Page.RowCount);r++)
                    items.Add(new Text(string.Join(" | ",chunk.Page.Columns.Select((c,i)=>c+"="+chunk.Page.GetValue(r,i).DisplayText(70)))){Class="note"});
            }
        }
        var focus=_advancedFocus.Value;
        if(focus==AdvancedFocus.Cq)
            return new Div{Class="panel",Children=[..items.Take(commonCount),..items.Skip(cqStart).Take(backfillStart-cqStart)]};
        if(focus==AdvancedFocus.Backfill)
            return new Div{Class="panel",Children=[..items.Take(commonCount),..items.Skip(rollupStart).Take(cqFormStart-rollupStart),..items.Skip(backfillStart)]};
        throw new InvalidOperationException("Unknown advanced management focus.");
    }
}
