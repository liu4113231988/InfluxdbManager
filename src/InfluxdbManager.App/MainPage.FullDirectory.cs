using AwAUI.Controls;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private readonly State<InfluxHttpClient.FullDirectory?> _fullKeys=new((InfluxHttpClient.FullDirectory?)null),_fullDirectory=new((InfluxHttpClient.FullDirectory?)null);
    private readonly State<int> _fullSelected=new(-1);
    private readonly State<string> _fullTag=new("");
    private readonly ScrollController _fullKeysScroll=new(){ScrollbarWidth=ScrollbarWidth.None,ScrollAnchoring=false},
        _fullDirectoryScroll=new(){ScrollbarWidth=ScrollbarWidth.None,ScrollAnchoring=false};
    private static bool IsFullDirectory(QueryAction kind)=>kind is QueryAction.Tags or QueryAction.Values or QueryAction.Series;
    private void ResetFullDirectory()
    {
        _fullKeys.Value=null;_fullDirectory.Value=null;_fullSelected.Value=-1;_fullTag.Value="";
        _fullKeysScroll.JumpTo(0,0);_fullDirectoryScroll.JumpTo(0,0);
    }

    private void StartFullDirectory(QueryAction kind,string? chosenTag=null,bool refreshKeys=false)
    {
        if(_busy.Value||_active.Value is not{} session||_metadataView.Value!=kind)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(dispatcher is null)return;
        var db=_queryDatabase.Value;var measurement=_measurement.Value;
        if(kind==QueryAction.Values)
        {
            if(chosenTag is not null&&_fullKeys.Value?.Items.Contains(chosenTag,StringComparer.Ordinal)!=true)return;
            if(refreshKeys)_fullKeys.Value=null;
            _fullTag.Value=chosenTag??(refreshKeys?_fullTag.Value:_tagKey.Value);
        }
        else {_fullKeys.Value=null;_fullTag.Value="";}
        _fullDirectoryScroll.JumpTo(0,0);_fullSelected.Value=-1;_fullDirectory.Value=null;
        if(_fullKeys.Value is null)_fullKeysScroll.JumpTo(0,0);
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;
        _status.Value="正在读取"+MetadataTitle(kind)+"…";
        _=LoadFullDirectoryAsync(session,db,measurement,kind,_fullTag.Value,_fullKeys.Value,source,_generation,dispatcher);
    }

    private async Task LoadFullDirectoryAsync(WorkspaceSession session,string db,string measurement,QueryAction kind,string tag,
        InfluxHttpClient.FullDirectory? keys,CancellationTokenSource source,long generation,IDispatcher dispatcher)
    {
        InfluxHttpClient.FullDirectory? data=null;string status;
        try
        {
            if(kind==QueryAction.Series)data=await session.Client.ReadMeasurementSeriesAsync(db,measurement,source.Token).ConfigureAwait(false);
            else if(kind==QueryAction.Tags)data=await session.Client.ReadTagKeysAsync(db,measurement,source.Token).ConfigureAwait(false);
            else
            {
                keys??=await session.Client.ReadTagKeysAsync(db,measurement,source.Token).ConfigureAwait(false);
                if(!keys.Items.Contains(tag,StringComparer.Ordinal))tag="";
                if(tag.Length>0)data=await session.Client.ReadTagValuesAsync(db,measurement,tag,source.Token).ConfigureAwait(false);
            }
            status=data is not null?$"{(kind==QueryAction.Series?"序列":MetadataTitle(kind))}：{data.Items.Count} 项"+(data.HasMore?"（达到安全上限，非完整）":""):
                $"标签键：{keys?.Items.Count??0} 项"+(keys?.HasMore==true?"（达到安全上限，非完整）":"")+"；请选择标签键。";
        }
        catch(OperationCanceledException){status="读取已取消或超时，未返回不完整结果。";}
        catch(InfluxClientException ex){status="元数据读取失败（"+ex.Failure+"）。";}
        catch(ArgumentException){status="数据库、测量或标签名称不受支持。";}
        catch{status="元数据读取失败，未返回不完整结果。";}
        try{dispatcher.Post(()=>{
            if(generation!=_generation||!ReferenceEquals(session,_active.Value)||_metadataView.Value!=kind||_queryDatabase.Value!=db||_measurement.Value!=measurement)return;
            _busy.Value=false;_request=null;_fullKeys.Value=keys;_fullDirectory.Value=data;
            _fullTag.Value=kind==QueryAction.Values?tag:"";
            if(kind==QueryAction.Values)_tagKey.Value=tag;
            _status.Value=status;
        });}catch(ObjectDisposedException){}catch(InvalidOperationException){}
        finally{source.Dispose();}
    }

    private Node BuildDirectoryList(InfluxHttpClient.FullDirectory? data,bool keyPicker)
    {
        var scroll=keyPicker?_fullKeysScroll:_fullDirectoryScroll;
        var items=data?.Items??Array.Empty<string>();
        int first=Math.Clamp((int)Math.Floor(scroll.ReactiveOffsetY/ResultRowHeight),0,Math.Max(0,items.Count-1));
        int visible=Math.Clamp((int)Math.Ceiling(scroll.ViewportSize.Height/ResultRowHeight)+6,20,80);
        int end=Math.Min(items.Count,first+visible);
        var rows=new List<Node>();AddRowSpacer(rows,first);
        for(int i=first;i<end;i++)
        {
            int index=i;string value=items[i];
            bool selected=keyPicker?value==_fullTag.Value:_fullSelected.Value==i;
            var button=ActionButton(keyPicker?"tag-"+value:$"metadata-cell-{i}-0",
                new ResultValue(ResultValueKind.String,value).DisplayText(256),
                ()=>{if(keyPicker)StartFullDirectory(QueryAction.Values,value);else _fullSelected.Value=index;},!_busy.Value,selected);
            button.Class="grid-cell metadata-directory-cell"+(selected?" grid-selected":"");
            rows.Add(new Div{Id=(keyPicker?"metadata-tag-row-":"metadata-directory-row-")+i,Class="metadata-directory-row"+(i%2==0?"":" alt-row"),
                Children=[new Text((i+1).ToString(System.Globalization.CultureInfo.InvariantCulture)){Class="grid-index"},button]});
        }
        AddRowSpacer(rows,items.Count-end);
        if(items.Count==0)rows.Add(new Text(_busy.Value?"正在读取…":"无数据"){Class="empty-result"});
        return DialogScroll(new Div{Id=keyPicker?"metadata-key-list":"metadata-grid",Class="metadata-directory-list",Children=[..rows]},scroll,
            keyPicker?"metadata-keys-scrollbar":"metadata-directory-scrollbar");
    }

    private Node BuildFullDirectoryResult(QueryAction kind)
    {
        var data=_fullDirectory.Value;bool busy=_busy.Value;
        int selected=_fullSelected.Value;bool canCopy=data is not null&&selected>=0&&selected<data.Items.Count&&!busy;
        string Count(InfluxHttpClient.FullDirectory? d)=>d is null?"":$"{d.Items.Count} 项"+(d.HasMore?"（达到安全上限，非完整）":"");
        var result=new Div{Class="metadata-directory-values",Children=[
            new Div{Class="work-toolbar",Children=[
                new Text(kind==QueryAction.Values&&_fullTag.Value.Length>0?_fullTag.Value+" · "+Count(data):Count(data)){Class="note"},
                ActionButton("metadata-copy","复制原始值",()=>{if(data is not null)_=CopyDirectoryValueAsync(data,selected);},canCopy),
                Menu("metadata-export-menu","导出",data is not null&&!busy,
                    MenuAction("metadata-export-all","已加载记录 CSV…",()=>ExportFullDirectory(kind,data!,QueryExportFormat.CsvWide)),
                    MenuAction("metadata-export-json","已加载记录 JSON…",()=>ExportFullDirectory(kind,data!,QueryExportFormat.Json)))
            ]},
            BuildDirectoryList(data,false),
            new Text(canCopy?new ResultValue(ResultValueKind.String,data!.Items[selected]).DisplayText(500):""){Class="result-detail"}
        ]};
        var content=kind==QueryAction.Values?new Div{Class="metadata-directory-split",Children=[
            new Div{Class="metadata-directory-keys",Children=[new Text("标签键 · "+Count(_fullKeys.Value)){Class="note"},BuildDirectoryList(_fullKeys.Value,true)]},result
        ]}:new Div{Class="metadata-directory-split",Children=[result]};
        return new Div{Id="result-pane",Class="result-pane",Children=[
            new Div{Class="pane-heading",Children=[new Text(MetadataTitle(kind)){Class="pane-title"},
                new Text(_queryDatabase.Value+" / "+_measurement.Value+" · 只读元数据"){Class="note"},
                ActionButton("metadata-refresh","刷新",()=>StartFullDirectory(kind,refreshKeys:true),!busy),
                ActionButton("metadata-back","返回查询结果",CloseMetadataView,!busy,true)]},
            content
        ]};
    }

    private async Task CopyDirectoryValueAsync(InfluxHttpClient.FullDirectory data,int index)
    {
        if(_busy.Value||!ReferenceEquals(data,_fullDirectory.Value)||index<0||index>=data.Items.Count)return;
        var clipboard=Root?.Platform.Clipboard;var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        if(clipboard?.IsSupported!=true||dispatcher is null){_status.Value="当前平台剪贴板不可用。";return;}
        long generation=_generation;bool ok=false;
        try{ok=await clipboard.SetTextAsync(data.Items[index]).ConfigureAwait(false);}catch{}
        try{dispatcher.Post(()=>{if(generation==_generation&&ReferenceEquals(data,_fullDirectory.Value))_status.Value=ok?"已复制元数据原始值。":"复制失败。";});}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }
    private void ExportFullDirectory(QueryAction kind,InfluxHttpClient.FullDirectory data,QueryExportFormat format)
    {
        if(_busy.Value||!ReferenceEquals(data,_fullDirectory.Value)||_active.Value is not{} session||_metadataView.Value!=kind)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;var provider=Root?.Platform.Files;
        if(dispatcher is null||_exportPicker is null&&provider?.IsSupported!=true){_status.Value="当前平台不支持本地保存位置选择。";return;}
        string db=_queryDatabase.Value,measurement=_measurement.Value,tag=_fullTag.Value;
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;_fileOperation.Value=true;
        _status.Value="请选择元数据导出位置…";
        _=ExportUiAsync(session,null,db,null,FullQueryTimeout,format,provider,source,_generation,dispatcher,
            metadataSource:token=>DirectoryChunks(data,kind,measurement,tag,token),metadataTitle:"导出已加载"+MetadataTitle(kind)+(data.HasMore?"（非完整）":""));
    }

    private static async IAsyncEnumerable<QueryStreamChunk> DirectoryChunks(InfluxHttpClient.FullDirectory data,QueryAction kind,string measurement,string tag,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        string[] columns=kind==QueryAction.Values?["key","value"]:kind==QueryAction.Tags?["tagKey"]:["key"];
        var buffer=new List<IReadOnlyList<ResultValue>>();long chars=0;
        foreach(var value in data.Items)
        {
            token.ThrowIfCancellationRequested();
            long length=value.Length+(kind==QueryAction.Values?tag.Length:0);
            if(buffer.Count>0&&(buffer.Count>=200||chars+length>QueryResultPage.MaxTextChars-64))
            {yield return new(0,measurement,[],false,new QueryResultPage(columns,buffer));buffer.Clear();chars=0;await Task.Yield();}
            buffer.Add(kind==QueryAction.Values?[new(ResultValueKind.String,tag),new(ResultValueKind.String,value)]:[new(ResultValueKind.String,value)]);
            chars+=length;
        }
        if(buffer.Count>0||data.Items.Count==0)yield return new(0,measurement,[],false,new QueryResultPage(columns,buffer));
    }
}
