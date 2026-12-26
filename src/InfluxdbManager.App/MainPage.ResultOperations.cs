using AwAUI.UI;
using AwAUI.Threading;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;
internal sealed partial class MainPage
{
    private readonly State<bool> _showFullValue=new(false);
    private int CurrentBatch=>_active.Value?.Cache is not null?_diskIndex.Value:_streamPages.Value.Count>0?_streamIndex.Value:0;
    private bool IsRowSelected(int row)=>_active.Value?.SelectedRows.Contains(new(CurrentBatch,row))==true;
    private void ToggleResultRow(int row)
    {
        if(_busy.Value||_active.Value is not{} session||_result.Value is not{} page||row<0||row>=page.RowCount)return;
        var key=new ResultRowRef(CurrentBatch,row);
        if(!session.SelectedRows.Remove(key))
        {
            if(session.SelectedRows.Count>=10000){_status.Value="最多选择 10000 行，完整导出不受此限制。";return;}
            session.SelectedRows.Add(key);
        }
        _editorRevision.Value++;
    }
    private void SelectBatchRows()
    {
        if(_busy.Value||_active.Value is not{} session||_result.Value is not{} page)return;
        long count=LogicalPageEnd-LogicalPageStart;
        if(count>10000){_status.Value="本页超过 10000 行选择上限；请缩小每页记录数或完整导出。";return;}
        var group=CurrentResultGroup;
        var missing=new List<ResultRowRef>();
        for(long row=LogicalPageStart;row<LogicalPageEnd;row++)
        {
            var location=group is null?(CurrentBatch,checked((int)row)):group.LocateRow(row);
            var key=new ResultRowRef(location.Item1,location.Item2);
            if(!session.SelectedRows.Contains(key))missing.Add(key);
        }
        if(session.SelectedRows.Count+missing.Count>10000){_status.Value="超过 10000 行选择上限。";return;}
        foreach(var row in missing)session.SelectedRows.Add(row);
        _editorRevision.Value++;
    }
    private SelectionSource CaptureSelection(WorkspaceSession session)
    {
        IReadOnlyList<QueryStreamChunk> source=_streamPages.Value;
        if(source.Count==0&&session.Cache is null&&_result.Value is{} page)
            source=[new QueryStreamChunk(0,_measurement.Value,[],false,page)];
        return new(session.Cache,source,session.SelectedRows);
    }
    private static string TimeModeLabel(ResultTimeMode mode)=>mode switch
    {ResultTimeMode.Raw=>"原始",ResultTimeMode.Utc=>"UTC",ResultTimeMode.Local=>"本地时间",ResultTimeMode.EpochNanoseconds=>"Epoch ns",_=>"Epoch ms"};
    private string DisplayResultCell(QueryResultPage page,int r,int c)=>
        page.Columns[c].Equals("time",StringComparison.OrdinalIgnoreCase)?
        ResultTime.Display(page.GetValue(r,c),_active.Value?.TimeMode??_settings.Value.TimeMode):page.GetValue(r,c).DisplayText(70);
    private int DisplayRow(QueryResultPage page,int position)
    {
        var s=_active.Value;
        return ReferenceEquals(s?.SortPage,page)&&s?.SortOrder is{} order?order[position]:position;
    }
    private void SortResult(QueryResultPage page,int column)
    {
        if(_busy.Value||!ReferenceEquals(_result.Value,page)||_active.Value is not{} s)return;
        bool descending=ReferenceEquals(s.SortPage,page)&&s.SortColumn==column&&!s.SortDescending;
        // Sort only the loaded chunk intersection with the current logical page.
        int first=(int)Math.Max(0,LogicalPageStart-ResultPosition.RowOffset);
        int end=(int)Math.Min(page.RowCount,LogicalPageEnd-ResultPosition.RowOffset);
        var sorted=ResultSort.Order(page,column,descending).Where(r=>r>=first&&r<end).ToArray();
        var order=Enumerable.Range(0,page.RowCount).ToArray();
        Array.Copy(sorted,0,order,first,sorted.Length);
        s.SortPage=page;s.SortColumn=column;s.SortDescending=descending;s.SortOrder=order;_rowOffset.Value=first;_cell.Value=null;SyncResultNavigation();
        _status.Value="已按当前加载区排序（不改变整页其他记录及导出顺序）。";
        _editorRevision.Value++;
    }
    private string SortMarker(QueryResultPage page,int column)
    {
        var s=_active.Value;return ReferenceEquals(s?.SortPage,page)&&s?.SortColumn==column?(s.SortDescending?" ▼":" ▲"):"";
    }
    private string ResultColumnStyle(QueryResultPage page,int column)
    {
        static int Estimate(string text)
        {
            int px=27;
            foreach(char c in text.Take(70))px+=c>127?14:8;
            return px;
        }
        int pixels=Estimate(page.Columns[column]);
        // Bounded sample from the physical batch; sorting and paging don't change widths.
        for(int r=0;r<Math.Min(page.RowCount,24);r++)
            pixels=Math.Max(pixels,Estimate(DisplayResultCell(page,r,column)));
        if(page.Columns[column].Equals("time",StringComparison.OrdinalIgnoreCase))pixels=Math.Max(pixels,256);
        return "width:"+Math.Clamp(pixels,95,420).ToString(System.Globalization.CultureInfo.InvariantCulture)+"px;";
    }
    private Node BuildResultTools(QueryResultPage? page,bool busy)
    {
        _=_editorRevision.Value;var session=_active.Value!;
        int count=session.SelectedRows.Count;var mode=session.TimeMode??_settings.Value.TimeMode;
        var items=new List<Node>{
            new Div{Class="work-toolbar",Children=[
                new Text($"已选 {count} 行"){Class="note"},
                ActionButton("select-batch-rows","本页全选",SelectBatchRows,!busy&&page?.RowCount>0),
                ActionButton("clear-selected-rows","清除",()=>{session.SelectedRows.Clear();_editorRevision.Value++;},!busy&&count>0),
                Menu("selection-menu","所选行",true,
                    MenuAction("copy-selected-json","复制 JSON",()=>CopySelectedAsync(QueryExportFormat.Json),!busy&&count>0),
                    MenuAction("copy-selected-csv","复制 CSV",()=>CopySelectedAsync(QueryExportFormat.CsvWide),!busy&&count>0),
                    MenuAction("export-selected-json","导出 JSON",()=>StartSelectedExport(QueryExportFormat.Json),!busy&&count>0),
                    MenuAction("export-selected-csv","导出 CSV",()=>StartSelectedExport(QueryExportFormat.CsvWide),!busy&&count>0),
                    MenuAction("export-selected-long","导出长表 CSV",()=>StartSelectedExport(QueryExportFormat.Csv),!busy&&count>0)),
                ActionButton("clear-result-sort","恢复顺序",()=>{session.SortPage=null;session.SortOrder=null;_editorRevision.Value++;},!busy&&page is not null&&ReferenceEquals(session.SortPage,page)),
                ActionButton("show-full-cell",_showFullValue.Value?"隐藏值":"查看值",()=>_showFullValue.Value=!_showFullValue.Value,!busy&&_cell.Value is not null),
                Menu("time-menu","时间："+TimeModeLabel(mode),!busy,Enum.GetValues<ResultTimeMode>().Select(t=>(Node)MenuAction("time-mode-"+t,TimeModeLabel(t),()=>{session.TimeMode=t;_editorRevision.Value++;},!busy)).ToArray())
            ]}
        };
        if(_showFullValue.Value&&page is not null&&_cell.Value is{} cell)
        {
            var v=page.GetValue(cell.Row,cell.Col);
            string raw=v.Kind==ResultValueKind.Missing?"(缺失)":v.Kind==ResultValueKind.Null?"NULL":v.Value??"";
            if(raw.Length>128*1024)raw=raw[..(128*1024)]+"…（原值可复制/导出）";
            items.Add(new TextArea{Id="result-full-value",AriaLabel="完整值预览",Value=raw,ReadOnly=true,Style="height:80px;width:100%;flex-shrink:0;"});
        }
        return new Div{Class="result-tools",Children=[..items]};
    }
    private void StartSelectedExport(QueryExportFormat format)
    {
        if(_busy.Value||_active.Value is not{} session||session.SelectedRows.Count==0)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;var provider=Root?.Platform.Files;
        if(dispatcher is null||_exportPicker is null&&provider?.IsSupported!=true){_status.Value="本地保存位置不可用。";return;}
        SelectionSource selection;
        try{selection=CaptureSelection(session);}catch{_status.Value="所选行无效。";return;}
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;_fileOperation.Value=true;
        _status.Value="请选择所选行导出位置…";
        _=ExportUiAsync(session,null,_queryDatabase.Value,null,FullQueryTimeout,format,provider,source,_generation,dispatcher,selection);
    }
    // Prepare a bounded clipboard payload without changing clipboard until serialization succeeds.
    private void CopySelectedAsync(QueryExportFormat format)
    {
        if(_busy.Value||_active.Value is not{} session||session.SelectedRows.Count==0)return;
        var clipboard=Root?.Platform.Clipboard;var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(clipboard?.IsSupported!=true||dispatcher is null){_status.Value="剪贴板不可用；可以导出所选行。";return;}
        SelectionSource selection;
        try{selection=CaptureSelection(session);}catch{_status.Value="所选行无效。";return;}
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;long generation=_generation;
        _busy.Value=true;_fileOperation.Value=true;_status.Value="正在组织所选行…";
        _=Task.Run(async()=>
        {
            string? data=null;string status;
            try{data=await selection.ClipboardTextAsync(format,source.Token).ConfigureAwait(false);status="已读取所选行。";}
            catch(OperationCanceledException){status="复制已取消。";}
            catch{status="复制失败：选择过大或 CSV 列结构不同，请直接导出 JSON/长表 CSV。";}
            try{dispatcher.Post(()=>
            {
                if(generation!=_generation||!ReferenceEquals(_active.Value,session)){source.Dispose();return;}
                if(data is null){_busy.Value=false;_fileOperation.Value=false;_request=null;_status.Value=status;source.Dispose();return;}
                _=PublishClipboardAsync(data);
                async Task PublishClipboardAsync(string text)
                {
                    bool ok=false;try{if(!source.IsCancellationRequested)ok=await clipboard.SetTextAsync(text).ConfigureAwait(false);}catch{}
                    finally{source.Dispose();}
                    try{dispatcher.Post(()=>{if(generation==_generation&&ReferenceEquals(_active.Value,session)){_busy.Value=false;_fileOperation.Value=false;_request=null;_status.Value=ok?$"已复制所选 {selection.RowCount} 行。":"复制失败或已取消。";}});}catch(InvalidOperationException){}
                }
            });}catch(InvalidOperationException){source.Dispose();}
        });
    }
}
