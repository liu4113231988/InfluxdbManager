using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private const int MaxTabsPerConnection=8, MaxTabsTotal=16;
    private bool CanAddQueryTab(WorkspaceSession session)=>session.Tabs.Count<MaxTabsPerConnection&&
        _sessions.Value.Sum(s=>s.Tabs.Count)<MaxTabsTotal;
    private bool TabsIdle=>_queryMode.Value&&!_busy.Value&&!_mutating.Value&&!_managementMode.Value;

    private void NewCurrentQueryTab()
    {
        if(_active.Value is{} s)NewQueryTab(new(s,string.IsNullOrEmpty(_queryDatabase.Value)?null:_queryDatabase.Value));
    }

    private void NewQueryTab(ObjectTarget target,bool generate=true)
    {
        if(!TabsIdle||!ReferenceEquals(_active.Value,target.Session)||!CanAddQueryTab(target.Session))return;
        var s=target.Session;
        var db=target.Database??s.Profile.Database??"";
        if(s.Profile.Database is{} scope&&db!=scope)return;
        if(target.Database is not null&&db!=_queryDatabase.Value&&!_databases.Value.Contains(db))return;
        // Save BEFORE changing any target, so a right-click on another database
        // cannot clear the old document's result or edit history.
        var sameDb=db==_queryDatabase.Value;
        var measurement=target.Measurement??"";
        var next=new QueryTab(s.NextTabNumber++){
            DatabasesLoaded=s.DatabasesLoaded,MeasurementsLoaded=sameDb&&s.MeasurementsLoaded,
            Snapshot=new(db,measurement,"","",sameDb?_measurementOffset.Value:0,
                _databases.Value,sameDb?_measurements.Value:[],sameDb?_retention.Value:null,
                null,null,null,null,null,0,0,null,"新建查询，未执行。")
        };
        s.Tabs.Add(next);
        SwitchQueryTab(s,next);
        if(generate&&measurement.Length>0)GenerateSql();
        _status.Value="已新建独立查询标签页，未执行。";
    }

    private void SwitchQueryTab(WorkspaceSession session,QueryTab tab)
    {
        if(!TabsIdle||!ReferenceEquals(_active.Value,session)||!session.Tabs.Contains(tab)||ReferenceEquals(session.Tab,tab))return;
        SaveWorkspace();
        ClearTest(); // cancels pending scroll/completion callbacks, without disposing the old tab's spool
        session.Tab=tab;
        RestoreTab(session);
        _editorRevision.Value++;
    }

    private void CloseQueryTab(WorkspaceSession session,QueryTab tab)
    {
        if(!TabsIdle||!ReferenceEquals(_active.Value,session)||session.Tabs.Count<=1||!session.Tabs.Contains(tab))return;
        int index=session.Tabs.IndexOf(tab);
        if(ReferenceEquals(session.Tab,tab))
            SwitchQueryTab(session,session.Tabs[index>0?index-1:1]);
        session.Tabs.Remove(tab);
        tab.Dispose();
        _editorRevision.Value++;
    }

    // A database/write mutation can invalidate cached results and object lists in
    // other documents of the same connection. Preserve SQL/history, not stale targets.
    private void InvalidateOtherQueryTabs(WorkspaceSession session, bool serverScoped)
    {
        ClearTreeBranches(session);
        foreach(var tab in session.Tabs)
        {
            if(ReferenceEquals(tab,session.Tab)||tab.Snapshot is not{} old)continue;
            tab.ReplaceCache(null);tab.SelectedRows.Clear();tab.SortPage=null;tab.SortOrder=null;
            tab.MeasurementsLoaded=false;
            if(serverScoped)tab.DatabasesLoaded=session.Profile.Database is not null;
            tab.Snapshot=old with{
                Database=serverScoped?session.Profile.Database??"":old.Database,
                Databases=serverScoped?(session.Profile.Database is{} db?[db]:[]):old.Databases,
                Measurement="",Tag="",Filter="",MeasurementOffset=0,Measurements=[],Retention=null,Fields=null,Tags=null,Values=null,Series=null,
                Result=null,RowOffset=0,ColumnOffset=0,Cell=null,Status="对象或数据已变更，查询文本保留，请刷新并重新执行。",StatusFailed=false,
                StreamPages=[],StreamIndex=0,DiskChunk=null,DiskIndex=0,ElapsedMs=null,FieldOffset=0,TagOffset=0,ValueOffset=0,SeriesOffset=0
            };
        }
    }

    private Node BuildQueryTabs()
    {
        _=_editorRevision.Value;
        var session=_active.Value!;
        bool idle=TabsIdle;
        var nodes=new List<Node>();
        foreach(var tab in session.Tabs)
        {
            bool current=ReferenceEquals(session.Tab,tab);
            string db=current?_queryDatabase.Value:tab.Snapshot?.Database??"";
            string name="查询 "+tab.Number+(db.Length==0?"":" · "+new ResultValue(ResultValueKind.String,db).DisplayText(18));
            var select=ActionButton("query-tab-"+tab.Number,name,()=>SwitchQueryTab(session,tab),idle);
            select.AriaLabel=name;
            var children=new List<Node>{select};
            if(session.Tabs.Count>1)
            {
                var close=ActionButton("query-tab-close-"+tab.Number,"×",()=>CloseQueryTab(session,tab),idle);
                close.AriaLabel="关闭"+name;children.Add(close);
            }
            nodes.Add(new Div{Key=tab,Class=current?"query-tab active":"query-tab",Children=[..children]});
        }
        var add=ActionButton("query-tab-add","+",NewCurrentQueryTab,idle&&CanAddQueryTab(session));add.AriaLabel="新建查询标签页";nodes.Add(add);
        return new Div{Id="query-tabs",Class="query-tabs",Children=[..nodes]};
    }
}
