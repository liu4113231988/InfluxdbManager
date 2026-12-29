using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private readonly State<ObjectTarget?> _measurementSearchTarget=new((ObjectTarget?)null);
    private readonly State<string> _measurementSearchTerm=new("");
    private readonly State<int> _measurementSearchOffset=new(0);
    private readonly State<IReadOnlyList<string>?> _measurementSearchResults=new((IReadOnlyList<string>?)null);
    private readonly State<string?> _measurementSearchSelected=new((string?)null);
    private readonly ScrollController _measurementSearchScroll=DialogController();

    private void ResetMeasurementSearch()
    {
        _measurementSearchTarget.Value=null;_measurementSearchTerm.Value="";
        ClearMeasurementSearchResults();
    }
    private void ClearMeasurementSearchResults()
    {
        _measurementSearchResults.Value=null;_measurementSearchSelected.Value=null;_measurementSearchOffset.Value=0;
        _measurementSearchScroll.JumpTo(0,0);
    }
    private bool CanSearchMeasurement(ObjectTarget target)=>
        !_busy.Value&&!_mutating.Value&&ReferenceEquals(_active.Value,target.Session)&&target.Database is{} db&&
        (target.Session.Profile.Database is null||target.Session.Profile.Database==db)&&
        (_databases.Value.Contains(db)||target.Session.Profile.Database==db);
    private ObjectTarget? MeasurementSearchCurrentTarget()
    {
        if(_active.Value is not{} session)return null;
        var selected=CurrentTreeTarget();
        string db=selected is{} actual&&ReferenceEquals(actual.Session,session)&&actual.Database is{} chosen?chosen:_queryDatabase.Value;
        return db.Length>0?new(session,db):null;
    }
    private void OpenCurrentMeasurementSearch()
    {
        if(MeasurementSearchCurrentTarget() is{} target)OpenMeasurementSearch(target,_treeFilter.Value);
    }
    private void OpenMeasurementSearch(ObjectTarget target,string initial="")
    {
        if(_managementMode.Value||!CanSearchMeasurement(target))return;
        OpenManagement();
        _measurementSearchTarget.Value=new(target.Session,target.Database);
        _measurementSearchTerm.Value=initial.Length<=128?initial:"";
        _status.Value="在所选数据库查找测量，不受对象树当前页限制。";
        if(InfluxHttpClient.IsMeasurementSearchTermSupported(_measurementSearchTerm.Value))LoadMeasurementSearch(0);
    }
    private void EditMeasurementSearch(string term)
    {
        if(_busy.Value)return;
        _measurementSearchTerm.Value=term;ClearMeasurementSearchResults();
        _status.Value=term.Length==0||InfluxHttpClient.IsMeasurementSearchTermSupported(term)?"输入名称的部分文字，点击查找。":"关键词包含不支持的字符或超过 128 字符，请调整。";
    }
    private void LoadMeasurementSearch(int offset)
    {
        if(_measurementSearchTarget.Value is not{} target||!CanSearchMeasurement(target)||offset<0||offset>1_000_000)return;
        string term=_measurementSearchTerm.Value,db=target.Database!;
        if(!InfluxHttpClient.IsMeasurementSearchTermSupported(term))
        {
            _status.Value="请输入 1–128 个有效字符；不支持引号、反斜杠、分号或控制字符。";return;
        }
        ClearMeasurementSearchResults();
        BeginAdvancedLoad(async(client,token)=>
        {
            var names=await client.SearchMeasurementsPageAsync(db,term,offset,token).ConfigureAwait(false);
            return ()=>
            {
                if(_measurementSearchTarget.Value!=target||_measurementSearchTerm.Value!=term)return;
                _measurementSearchResults.Value=names;_measurementSearchOffset.Value=offset;
                _status.Value=$"查找结果：{names.Count} 项 · 偏移 {offset}";
            };
        });
    }
    private void OpenSearchResult()
    {
        if(_measurementSearchTarget.Value is not{} target||!CanSearchMeasurement(target)||
            !CanAddQueryTab(target.Session)||_measurementSearchSelected.Value is not{} name||
            _measurementSearchResults.Value?.Contains(name)!=true)return;
        ResetManagement();
        NewQueryTab(new(target.Session,target.Database,name));
    }
    private Node BuildMeasurementSearchPanel()
    {
        var target=_measurementSearchTarget.Value!;
        bool enabled=!_busy.Value;
        var names=_measurementSearchResults.Value;
        var rows=new List<Node>{
            new Text("连接："+target.Session.Profile.Name+" · 数据库："+target.Database){Class="note"},
            Field("测量名称关键词（不区分大小写，按字面值匹配）","measurement-search-term",_measurementSearchTerm.Value,EditMeasurementSearch,enabled),
            new Div{Class="row",Children=[
                ActionButton("measurement-search-run","查找",()=>LoadMeasurementSearch(0),enabled&&InfluxHttpClient.IsMeasurementSearchTermSupported(_measurementSearchTerm.Value),true),
                ActionButton("measurement-search-prev","上一页",()=>LoadMeasurementSearch(_measurementSearchOffset.Value-200),enabled&&_measurementSearchOffset.Value>=200),
                ActionButton("measurement-search-next","下一页",()=>LoadMeasurementSearch(_measurementSearchOffset.Value+200),enabled&&names?.Count==200&&_measurementSearchOffset.Value<1_000_000)
            ]},
            new Text(_status.Value){Class="status"+(_status.Failed.Value?" status-error":"")}
        };
        if(names is not null)
        {
            var list=new List<Node>();
            for(int i=0;i<names.Count;i++)
            {
                string name=names[i];
                var row=ActionButton("measurement-search-result-"+i,new ResultValue(ResultValueKind.String,name).DisplayText(256),()=>_measurementSearchSelected.Value=name,enabled,_measurementSearchSelected.Value==name);
                row.AriaLabel=name;row.Class="measurement-search-row";list.Add(row);
            }
            if(list.Count==0)list.Add(new Text("无匹配测量"){Class="note"});
            rows.Add(DialogScroll(new Div{Class="database-list measurement-search-list",Children=[..list]},_measurementSearchScroll,"measurement-search-scrollbar",Math.Clamp(names.Count*34+10,60,120)));
            if(_measurementSearchSelected.Value is{} selected)rows.Add(new Text("已选择："+selected){Class="note"});
            rows.Add(ActionButton("measurement-search-open","新建独立查询",OpenSearchResult,enabled&&_measurementSearchSelected.Value is not null&&CanAddQueryTab(target.Session),true));
        }
        return new Div{Id="measurement-search-panel",Class="panel",Children=[..rows]};
    }
}
