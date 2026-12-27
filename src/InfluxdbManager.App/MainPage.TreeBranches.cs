using AwAUI.UI;
using AwAUI.Threading;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    // Each branch is a bounded, read-only page belonging to one connection and database.
    // Do not store these in QueryTab: browsing a tree is not an edit to a query document.
    private const int MaxExpandedBranches=4, MaxCachedBranches=8;
    private sealed class MeasurementBranch
    {
        public bool Expanded,Loaded;
        public int Offset;
        public IReadOnlyList<string> Names=[];
        public long LastUse;
    }
    private static MeasurementBranch? GetBranch(WorkspaceSession s,string? db)=>
        db is not null&&s.Branches.TryGetValue(db,out var branch)?branch:null;

    private bool IsBranchTarget(WorkspaceSession s,string db)=>
        !string.IsNullOrWhiteSpace(db)&&(s.Profile.Database is null||s.Profile.Database==db)&&
        (db==_queryDatabase.Value||_databases.Value.Contains(db));

    private MeasurementBranch? ExpandBranch(WorkspaceSession s,string db)
    {
        var branch=GetBranch(s,db);
        if(branch?.Expanded!=true&&s.Branches.Values.Count(x=>x.Expanded)>=MaxExpandedBranches)
        {
            _status.Value="最多同时展开 4 个数据库，请先收起一个。";
            return null;
        }
        if(branch is null)
        {
            if(s.Branches.Count>=MaxCachedBranches)
            {
                var old=s.Branches.Where(x=>!x.Value.Expanded).MinBy(x=>x.Value.LastUse);
                s.Branches.Remove(old.Key);
            }
            branch=new();s.Branches.Add(db,branch);
        }
        branch.Expanded=true;branch.LastUse=++s.BranchClock;_treeRevision.Value++;
        return branch;
    }

    private void ApplyBranchToQuery(WorkspaceSession s,string db)
    {
        var branch=GetBranch(s,db);
        _measurements.Value=branch?.Loaded==true?branch.Names:[];
        _measurementOffset.Value=branch?.Offset??0;
        s.MeasurementsLoaded=branch?.Loaded==true;
    }

    private void ToggleTreeBranch(WorkspaceSession s,string db)
    {
        if(_busy.Value||_managementMode.Value||!ReferenceEquals(_active.Value,s)||!IsBranchTarget(s,db))return;
        if(GetBranch(s,db) is {Expanded:true} open)
        {
            open.Expanded=false;open.LastUse=++s.BranchClock;_treeRevision.Value++;return;
        }
        if(ExpandBranch(s,db) is not{} branch)return;
        if(!branch.Loaded)LoadTreeBranch(s,db,branch.Offset);
        else _status.Value=$"测量列表：{branch.Names.Count} 项（已缓存）";
    }

    private void SelectDatabaseNode(ObjectTarget target)
    {
        if(_busy.Value||_managementMode.Value||!ReferenceEquals(_active.Value,target.Session)||target.Database is not{} db)return;
        var s=target.Session;if(!IsBranchTarget(s,db))return;
        // Clicking the database name explicitly binds the current document;
        // clicking the chevron only browses. Re-clicking a bound name preserves
        // the existing collapse/expand gesture.
        SelectTreeTarget(target);
        if(db==_queryDatabase.Value){if(GetBranch(s,db) is {Expanded:true,Loaded:false} failed)LoadTreeBranch(s,db,failed.Offset);else ToggleTreeBranch(s,db);return;}
        if(ExpandBranch(s,db) is null)return;
        SetQueryDatabase(db);
        LoadTreeBranch(s,db,0);
    }

    private void LoadTreeBranch(WorkspaceSession s,string db,int offset)
    {
        if(_busy.Value||_mutating.Value||!ReferenceEquals(_active.Value,s)||!IsBranchTarget(s,db)||offset<0||offset>1_000_000)return;
        if(ExpandBranch(s,db) is not{} branch)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(dispatcher is null)return;
        InvalidateRequest();
        branch.Loaded=false;branch.Offset=offset;branch.Names=[];
        if(db==_queryDatabase.Value)ApplyBranchToQuery(s,db);
        _treeRevision.Value++;
        var source=new CancellationTokenSource();_request=source;
        _busy.Value=true;_status.Value="正在加载测量："+db;
        _=QueryAsync(s,db,"","",offset,0,QueryAction.Measurements,source,_generation,dispatcher);
    }

    private void CompleteBranch(WorkspaceSession s,string db,int offset,IReadOnlyList<string> names)
    {
        if(GetBranch(s,db) is not{} branch)return;
        branch.Offset=offset;branch.Names=names;branch.Loaded=true;branch.LastUse=++s.BranchClock;
        if(db==_queryDatabase.Value)ApplyBranchToQuery(s,db);
        _treeRevision.Value++;
    }

    private void ClearTreeBranches(WorkspaceSession s)
    {
        s.Branches.Clear();s.MeasurementsLoaded=false;_measurements.Value=[];_measurementOffset.Value=0;
        _treeRevision.Value++;
    }

    private void PruneTreeBranches(WorkspaceSession s,IReadOnlyList<string> databases)
    {
        var valid=databases.ToHashSet(StringComparer.Ordinal);
        foreach(var db in s.Branches.Keys.Where(db=>!valid.Contains(db)).ToArray())s.Branches.Remove(db);
        ApplyBranchToQuery(s,_queryDatabase.Value);
        _treeRevision.Value++;
    }

    private void SynchronizeDatabaseList(WorkspaceSession s,IReadOnlyList<string> databases,bool loaded=true)
    {
        foreach(var tab in s.Tabs)
        {
            tab.DatabasesLoaded=loaded;
            if(!ReferenceEquals(tab,s.Tab)&&tab.Snapshot is{} old)
                tab.Snapshot=old with{Databases=databases};
        }
    }

    private static Node TreePageButton(string id,string label,string description,Action action,bool enabled)
    {
        var button=ActionButton(id,label,action,enabled);button.AriaLabel=description;return button;
    }

    // Stable unique id for a non-active database's measurement (including duplicate
    // measurement names). Current-query measurement ids retain existing automation ids.
    private static string BranchMeasurementId(string db,string name)=>
        "branch-measurement-"+Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(db))+"-"+Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(name));
}
