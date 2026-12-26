using System.Globalization;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using AwAUI.Controls;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;
internal sealed partial class MainPage
{
    private sealed record WriteDraft(string Policy="autogen",string Measurement="",string TagKey="",string TagValue="",
        string Field="value",PointFieldType Type=PointFieldType.Float,string Value="",string Timestamp="",WritePrecision Precision=WritePrecision.Nanoseconds,
        string Lines="");
    private sealed record WritePlan(WorkspaceSession Session,string Database,string Policy,PreparedLineProtocol Prepared);
    private readonly State<bool> _writeMode=new(false);
    private readonly State<WriteDraft> _writeDraft=new(new());
    private readonly State<WritePlan?> _writePlan=new((WritePlan?)null);
    private readonly State<string> _writeConfirm=new("");
    private readonly State<bool> _writing=new(false);

    private void DisposeWritePlan()
    {
        var old=_writePlan.Value;_writePlan.Value=null;_writeConfirm.Value="";
        old?.Prepared.Dispose();
    }
    private void ResetWrite(){DisposeWritePlan();_writeDraft.Value=new();}
    private void OpenWrite()
    {
        if(_busy.Value||_active.Value is null||string.IsNullOrWhiteSpace(_queryDatabase.Value))return;
        ResetWrite();_writeMode.Value=true;_writeDraft.Value=new(Measurement:_measurement.Value);
        _status.Value="选择明确保留策略、数据点或 LP 文件；先验证预览，再确认写入。";
    }
    private void EditWrite(Func<WriteDraft,WriteDraft> edit)
    {
        if(_busy.Value)return;_writeDraft.Value=edit(_writeDraft.Value);DisposeWritePlan();
    }
    private void PrepareWrite(int mode)
    {
        if(_busy.Value||_active.Value is not{} session||!_writeMode.Value)return;
        DisposeWritePlan();var d=_writeDraft.Value;
        string database=_queryDatabase.Value;string? text=null;
        try
        {
            if(string.IsNullOrWhiteSpace(database)||string.IsNullOrWhiteSpace(d.Policy))throw new ArgumentException();
            if(mode==0)
            {
                var tags=new List<KeyValuePair<string,string>>();
                if(d.TagKey.Length!=0||d.TagValue.Length!=0)tags.Add(new(d.TagKey,d.TagValue));
                long? timestamp=d.Timestamp.Length==0?null:long.Parse(d.Timestamp,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture);
                text=LineProtocol.Point(d.Measurement,tags,[(d.Field,d.Type,d.Value)],timestamp,d.Precision);
            }
            else if(mode==1)text=d.Lines;
        }
        catch(Exception ex) when(ex is ArgumentException or FormatException or OverflowException)
        {_status.Value="写入参数无效，请核对库、RP、测量、字段类型、Tag 和时间戳。";return;}
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        var provider=Root?.Platform.Files;
        if(mode==2&&_localPicker is null&&provider?.IsSupported!=true){_status.Value="本地文件选择器不可用。";return;}
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;
        _status.Value="正在验证 Line Protocol 并生成只读预览；没有发送写入。";
        _=PrepareWriteAsync(session,database,d.Policy,d.Precision,mode,text,provider,source,_generation,dispatcher);
    }

    private async Task PrepareWriteAsync(WorkspaceSession session,string db,string rp,WritePrecision precision,int mode,string? text,StorageProvider? provider,
        CancellationTokenSource source,long generation,IDispatcher dispatcher)
    {
        PreparedLineProtocol? prepared=null;string status;
        try
        {
            if(mode==2)
            {
                string? path=await PickLocalAsync(LocalFileKind.LineProtocol,provider,source.Token).ConfigureAwait(false);
                source.Token.ThrowIfCancellationRequested();
                if(!string.IsNullOrEmpty(path))prepared=await PreparedLineProtocol.FromFileAsync(path,precision,source.Token).ConfigureAwait(false);
            }
            else prepared=await PreparedLineProtocol.FromTextAsync(text??"",precision,source.Token).ConfigureAwait(false);
            if(prepared?.HasLiteralBackslash==true&&session.Profile.MiniInflux)
            {prepared.Dispose();prepared=null;throw new InvalidDataException("MiniInflux 0.11.0 会丢失字面反斜杠；请勿写入该格式，原数据未修改");}
            status=prepared is null?"已取消文件选择。":$"预览验证通过：{prepared.Points:N0} 个点 / {prepared.Bytes:N0} 字节。尚未写入。";
        }
        catch(OperationCanceledException){status="已取消预览；未写入数据。";}
        catch(InvalidDataException ex){status="预览失败："+ex.Message+"；未写入。";}
        catch{status="文件、编码或参数错误；未写入数据。";}
        finally{source.Dispose();}
        try{dispatcher.Post(()=>
        {
            if(generation!=_generation||!ReferenceEquals(_active.Value,session)||!_writeMode.Value)
            {prepared?.Dispose();return;}
            _request=null;_busy.Value=false;_status.Value=status;
            if(prepared is not null)_writePlan.Value=new(session,db,rp,prepared);
        });}catch(ObjectDisposedException){prepared?.Dispose();}catch(InvalidOperationException){prepared?.Dispose();}
    }

    private void ConfirmWrite(WritePlan plan)
    {
        if(_busy.Value||!ReferenceEquals(_writePlan.Value,plan)||!ReferenceEquals(_active.Value,plan.Session)||
            _queryDatabase.Value!=plan.Database||_writeConfirm.Value!=plan.Database+"/"+plan.Policy)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        int batch=_settings.Value.WriteBatchPoints,timeout=_settings.Value.WriteTimeoutSeconds;
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;
        _busy.Value=true;_writing.Value=true;_mutating.Value=true;
        _status.Value="正在按批次写入；取消可能仅停止后续批次，绝不自动重试。";
        _=WriteAsync(plan,batch,timeout,source,_generation,dispatcher);
    }
    private async Task WriteAsync(WritePlan plan,int batch,int timeout,CancellationTokenSource source,long generation,IDispatcher dispatcher)
    {
        string status;var clock=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result=await plan.Session.Client.WriteLineProtocolAsync(plan.Database,plan.Policy,plan.Prepared,batch,timeout,
                progress:r=>
                {
                    if(r.AcceptedBatches!=1&&clock.ElapsedMilliseconds<250)return;clock.Restart();
                    try{dispatcher.Post(()=>{if(generation==_generation)_status.Value=$"已确认 {r.AcceptedPoints:N0} 点 / {r.AcceptedBatches} 批。";});}
                    catch(InvalidOperationException){}
                },token:source.Token).ConfigureAwait(false);
            status=result.Complete?$"写入完成：服务器确认 {result.AcceptedPoints:N0} 点 / {result.AcceptedBatches} 批。":
                $"写入停止：已确认 {result.AcceptedPoints:N0} 点；当前批次最多 {result.UncertainPoints:N0} 点结果未知或部分成功；其余未提交。{result.Failure} 请核对后手动处理，不自动重试。";
        }
        catch{status="写入异常，实际结果可能未知。请查询目标核对，不自动重试。";}
        finally{source.Dispose();}
        try{dispatcher.Post(()=>
        {
            if(generation!=_generation||!ReferenceEquals(_active.Value,plan.Session)){plan.Prepared.Dispose();return;}
            _request=null;_busy.Value=false;_writing.Value=false;_mutating.Value=false;DisposeWritePlan();
            InvalidateOtherQueryTabs(plan.Session,false);
            ResetResult(dropCache:true);_measurements.Value=[];plan.Session.MeasurementsLoaded=false;ResetMeasurementObjects();_status.Value=status;
        });}catch(ObjectDisposedException){plan.Prepared.Dispose();}catch(InvalidOperationException){plan.Prepared.Dispose();}
    }

    private Node BuildWritePanel()
    {
        bool enabled=!_busy.Value;var d=_writeDraft.Value;
        var items=new List<Node>{
            new Text("数据写入 / Line Protocol 批量导入"){Class="section"},
            new Text("连接："+_active.Value?.Profile.Name+" · 目标库："+_queryDatabase.Value){Class="note"},
            new Div{Class="status",Children=[new Text(_status.Value)]},
            new Div{Class="row",Children=[
                ActionButton("write-back","返回对象管理",()=>{if(!_busy.Value){ResetWrite();_writeMode.Value=false;}},enabled),
                ActionButton("write-stop","停止后续写入",()=>{if(_writing.Value)try{_request?.Cancel();}catch(ObjectDisposedException){}},_writing.Value)
            ]},
            new Text("写入须验证既有 RP（需要读取元数据）；相同测量/Tag/时间可能覆盖字段。未给时间戳则由服务器决定。"){Class="note"},
            Field("目标保留策略","write-rp",d.Policy,v=>EditWrite(x=>x with{Policy=v}),enabled),
            new Div{Class="row",Children=[..Enum.GetValues<WritePrecision>().Select(p=>(Node)ActionButton("write-precision-"+p,p switch{WritePrecision.Nanoseconds=>"ns 纳秒",WritePrecision.Microseconds=>"μs 微秒",WritePrecision.Milliseconds=>"ms 毫秒",_=>"s 秒"},()=>EditWrite(x=>x with{Precision=p}),enabled,d.Precision==p))]}
        };
        if(_writePlan.Value is{} plan)
        {
            items.Add(new Text($"待写入：{plan.Database}/{plan.Policy} · {plan.Prepared.Points:N0} 点 · {plan.Prepared.Precision}"){Class="section"});
            foreach(string line in plan.Prepared.Preview)items.Add(new Text(line){Class="note"});
            items.Add(new Text("仅展示前 5 个点的有界预览；文件已验证并固定为临时快照。服务器确认数不是唯一新增点数。"){Class="note"});
            items.Add(Field("输入 库/RP 确认目标","write-confirm-target",_writeConfirm.Value,v=>_writeConfirm.Value=v,enabled));
            items.Add(new Div{Class="row",Children=[
                ActionButton("write-confirm","确认分批写入",()=>ConfirmWrite(plan),enabled&&_writeConfirm.Value==plan.Database+"/"+plan.Policy,true),
                ActionButton("write-cancel-preview","取消预览",DisposeWritePlan,enabled)
            ]});
            return new Div{Class="panel",Children=[..items]};
        }
        items.AddRange([
            new Text("结构化单点"){Class="section"},
            Field("测量","write-measurement",d.Measurement,v=>EditWrite(x=>x with{Measurement=v}),enabled),
            Field("Tag 键（可空）","write-tag-key",d.TagKey,v=>EditWrite(x=>x with{TagKey=v}),enabled),
            Field("Tag 值","write-tag-value",d.TagValue,v=>EditWrite(x=>x with{TagValue=v}),enabled),
            Field("Field 键","write-field",d.Field,v=>EditWrite(x=>x with{Field=v}),enabled),
            new Div{Class="row",Children=[..Enum.GetValues<PointFieldType>().Select(t=>(Node)ActionButton("write-type-"+t,t.ToString(),()=>EditWrite(x=>x with{Type=t}),enabled,d.Type==t))]},
            Field("Field 值","write-value",d.Value,v=>EditWrite(x=>x with{Value=v}),enabled),
            Field("整数 epoch 时间戳（可空 = 服务器当前时间，按上方精度）","write-time",d.Timestamp,v=>EditWrite(x=>x with{Timestamp=v}),enabled),
            ActionButton("write-point-preview","生成单点预览",()=>PrepareWrite(0),enabled),
            new Text("Line Protocol 文本或 UTF-8 文件（可含多 Tag、多 Field）"){Class="section"},
            new TextBox{Id="write-lines",Text=d.Lines,TextChanged=v=>EditWrite(x=>x with{Lines=v}),IsEnabled=enabled,AcceptsReturn=true,Style="height:140px;width:100%;"},
            new Div{Class="row",Children=[ActionButton("write-text-preview","校验文本并预览",()=>PrepareWrite(1),enabled),
                ActionButton("write-file-preview","选择 LP 文件并预览",()=>PrepareWrite(2),enabled)]},
            new Text("文件上限 256 MiB / 200 万点，每行最多 64 Ki 字符；每批最多所设置点数或 4 MiB。无修改源文件；错误行不会进入写入。"){Class="note"},
            ActionButton("write-cancel-prepare","取消预览读取",()=>{if(!_writing.Value)try{_request?.Cancel();}catch(ObjectDisposedException){}},_busy.Value&&!_writing.Value)
        ]);
        return new Div{Class="panel",Children=[..items]};
    }
}
