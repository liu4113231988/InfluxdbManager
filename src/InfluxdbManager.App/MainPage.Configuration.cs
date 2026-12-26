using System.Globalization;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;
internal enum LocalFileKind { ConnectionImport,ConnectionExport,LineProtocol }
internal sealed partial class MainPage
{
    private readonly Func<LocalFileKind,CancellationToken,Task<string?>>? _localPicker;
    private readonly SettingsStore _settingsStore;
    private readonly State<ManagerSettings> _settings=new(new());
    private readonly State<bool> _settingsWritable=new(false);
    private readonly State<bool> _configurationMode=new(false);
    private readonly State<ConnectionMergePlan?> _importPlan=new((ConnectionMergePlan?)null);
    private string _settingsRevision="";
    private sealed record SettingsDraft(UiTheme Theme=UiTheme.System,string Metadata="15",string Full="10",string Rows="25",string Batch="1000",string Write="60",ResultTimeMode TimeMode=ResultTimeMode.Raw)
    {
        internal static SettingsDraft From(ManagerSettings s)=>new(s.Theme,s.MetadataTimeoutSeconds.ToString(),s.FullQueryMinutes.ToString(),s.ResultRows.ToString(),s.WriteBatchPoints.ToString(),s.WriteTimeoutSeconds.ToString(),s.TimeMode);
        internal ManagerSettings Value()=>new(Theme,int.Parse(Metadata,NumberStyles.None,CultureInfo.InvariantCulture),int.Parse(Full,NumberStyles.None,CultureInfo.InvariantCulture),
            int.Parse(Rows,NumberStyles.None,CultureInfo.InvariantCulture),int.Parse(Batch,NumberStyles.None,CultureInfo.InvariantCulture),int.Parse(Write,NumberStyles.None,CultureInfo.InvariantCulture),TimeMode);
    }
    private readonly State<SettingsDraft> _settingsDraft=new(new());
    private void LoadSettings()
    {
        try{var snapshot=_settingsStore.Load();_settings.Value=snapshot.Settings;_settingsRevision=snapshot.Revision;_settingsWritable.Value=true;}
        catch{_settingsWritable.Value=false;_status.Value="设置文件异常，使用默认设置且不覆盖原文件。";}
        ApplyTheme();
    }
    private void ApplyTheme()
    {
        if(Root is not{} root)return;
        try{FluentTheme.SetCompact(root,compact:true);FluentTheme.SetVariant(root,_settings.Value.Theme switch{UiTheme.Light=>FluentThemeVariant.Light,UiTheme.Dark=>FluentThemeVariant.Dark,_=>FluentThemeVariant.System});}
        catch{_status.Value="主题应用失败；重启后按已保存设置尝试。";}
    }
    private void OpenSettings()
    {
        if(_queryMode.Value||_busy.Value)return;
        _importPlan.Value=null;_settingsDraft.Value=SettingsDraft.From(_settings.Value);_configurationMode.Value=true;
    }
    private void SaveSettings()
    {
        if(_busy.Value||!_settingsWritable.Value)return;
        try
        {
            var s=_settingsDraft.Value.Value();s.Validate();
            var snapshot=_settingsStore.Save(s,_settingsRevision);
            _settingsRevision=snapshot.Revision;_settings.Value=snapshot.Settings;
            _status.Value="设置已保存。连接元数据超时在重新打开查询会话后生效。";ApplyTheme();
        }
        catch(InvalidOperationException){_status.Value="其他进程已修改设置，请重启加载，未覆盖。";}
        catch(Exception ex) when(ex is FormatException or OverflowException or ArgumentException){_status.Value="设置范围无效，请检查各项数值。";}
        catch{_status.Value="设置保存失败，原文件保留。";}
    }
    private void ResetConfiguration(){_configurationMode.Value=false;_importPlan.Value=null;}
    private void ReturnFromConfiguration()
    {
        ResetConfiguration();
        if(_connectionDialog.Value!=ConnectionDialog.None)return;
        var previous=_returnSession;_returnSession=null;
        if(previous is not null&&_sessions.Value.Contains(previous))ActivateSession(previous);
    }
    private async Task<string?> PickLocalAsync(LocalFileKind kind,StorageProvider? provider,CancellationToken token)
    {
        if(_localPicker is not null)return await _localPicker(kind,token).ConfigureAwait(false);
        if(provider?.IsSupported!=true)throw new IOException("Local picker unavailable.");
        bool export=kind==LocalFileKind.ConnectionExport;
        var options=new FilePickerOptions{Title=export?"导出新版连接（不含密码）":kind==LocalFileKind.LineProtocol?"选择 UTF-8 Line Protocol 文件":"导入新版连接文件",
            DefaultExtension=kind==LocalFileKind.LineProtocol?"lp":"json",AllowMultiple=false,
            SuggestedFileName=export?"InfluxdbManager-connections-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json":""};
        var type=new FilePickerFileType(kind==LocalFileKind.LineProtocol?"Line Protocol":"JSON");
        if(kind==LocalFileKind.LineProtocol){type.Patterns.Add("*.lp");type.Patterns.Add("*.txt");}else type.Patterns.Add("*.json");
        options.FileTypes.Add(type);
        var file=export?await provider.SaveFileAsync(options).WaitAsync(token).ConfigureAwait(false):
            await provider.OpenFileAsync(options).WaitAsync(token).ConfigureAwait(false);
        return file?.Path;
    }
    private void StartArchive(bool import)
    {
        if(_busy.Value||_queryMode.Value||!_canSave.Value)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        var provider=Root?.Platform.Files;
        if(_localPicker is null&&provider?.IsSupported!=true){_status.Value="文件选择器不可用。";return;}
        ResetConfiguration();InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;
        _configurationMode.Value=true;_status.Value=import?"请选择新版连接导出文件…":"请选择新导出文件（不覆盖已有文件）…";
        _=ArchiveAsync(import,new(_items.Value,_revision),provider,source,_generation,dispatcher);
    }
    private async Task ArchiveAsync(bool import,ConnectionSnapshot snapshot,StorageProvider? provider,CancellationTokenSource source,long generation,IDispatcher dispatcher)
    {
        ConnectionMergePlan? plan=null;string status;
        try
        {
            string? path=await PickLocalAsync(import?LocalFileKind.ConnectionImport:LocalFileKind.ConnectionExport,provider,source.Token).ConfigureAwait(false);
            source.Token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(path))status="已取消文件操作。";
            else if(import)
            {
                var profiles=await ConnectionArchive.ReadAsync(path,source.Token).ConfigureAwait(false);
                plan=ConnectionArchive.Plan(snapshot,profiles);status=$"导入预览：新增 {plan.Added.Count}，重复跳过 {plan.Skipped}，同名重命名 {plan.Renamed}。尚未保存。";
            }
            else
            {
                var full=Path.GetFullPath(path);string config=Path.GetFullPath(_store.ConfigurationDirectory).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(full.StartsWith(config,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))throw new IOException("Config path forbidden.");
                await ConnectionArchive.ExportAsync(full,snapshot.Items,source.Token).ConfigureAwait(false);
                status=$"已导出 {snapshot.Items.Count} 个新版连接，不含密码、Token 或明文认证许可。";
            }
        }
        catch(OperationCanceledException){status="已取消操作，未替换连接配置。";}
        catch{status=import?"导入失败：仅支持新版导出格式，检查文件版本、大小、字段或连接数量。原配置未变。":"导出失败：使用可写新文件，不覆盖已有文件或配置。";}
        finally{source.Dispose();}
        try{dispatcher.Post(()=>
        {
            if(generation!=_generation)return;_request=null;_busy.Value=false;
            _status.Value=status;_importPlan.Value=plan;_configurationMode.Value=plan is not null;
            if(plan is null){ReturnFromConfiguration();_status.Value=status;}
        });}catch(ObjectDisposedException){}catch(InvalidOperationException){}
    }
    private void ConfirmImport(ConnectionMergePlan plan)
    {
        if(_busy.Value||!ReferenceEquals(plan,_importPlan.Value)||plan.BaseRevision!=_revision||!_canSave.Value)return;
        if(plan.Added.Count==0){ReturnFromConfiguration();_status.Value="没有新增连接。";return;}
        if(Persist(plan.Items)){ReturnFromConfiguration();_status.Value=$"已合并 {plan.Added.Count} 个连接，现有连接未覆盖。";}
    }
    private Node BuildConfigurationPanel()
    {
        bool enabled=!_busy.Value;
        if(_busy.Value)return new Div{Class="panel",Children=[new Text(_status.Value),ActionButton("config-cancel-busy","取消",()=>{ClearTest();_status.Value="已取消。";})]};
        if(_importPlan.Value is{} plan)
            return new Div{Class="panel",Children=[
                new Text("新版连接导入预览"){Class="section"},new Text(_status.Value){Class="status"},
                new Text("只合并新增；相同项跳过、同名不同配置自动重命名，不替换已有连接。"),
                new Div{Class="database-list",Children=[..plan.Added.Take(200).Select(x=>(Node)new Text(x))]},
                new Div{Class="row",Children=[ActionButton("config-import-confirm","确认合并",()=>ConfirmImport(plan),enabled,true),ActionButton("config-back","取消",ReturnFromConfiguration,enabled)]}
            ]};
        var d=_settingsDraft.Value;
        return new Div{Class="panel",Children=[
            new Text("系统设置"){Class="section"},
            new Text("主题、超时、结果显示与导入批次。设置保存在本机，不含认证秘密。"){Class="note"},
            new Div{Class="row",Children=[..Enum.GetValues<UiTheme>().Select(theme=>(Node)ActionButton("settings-theme-"+theme,theme==UiTheme.Light?"浅色":theme==UiTheme.Dark?"深色":"跟随系统",()=>_settingsDraft.Value=d with{Theme=theme},enabled,d.Theme==theme))]},
            Field("元数据与普通查询超时（5–120 秒）","settings-metadata",d.Metadata,v=>_settingsDraft.Value=_settingsDraft.Value with{Metadata=v},enabled),
            Field("完整查询/导出超时（1–30 分钟）","settings-full",d.Full,v=>_settingsDraft.Value=_settingsDraft.Value with{Full=v},enabled),
            new Text("时间列默认显示（原始值复制/导出不改变）"){Class="note"},
            new Div{Class="row",Children=[..Enum.GetValues<ResultTimeMode>().Select(mode=>(Node)ActionButton("settings-time-"+mode,TimeModeLabel(mode),()=>_settingsDraft.Value=_settingsDraft.Value with{TimeMode=mode},enabled,d.TimeMode==mode))]},
            Field("查询结果每组行数（10–100）","settings-rows",d.Rows,v=>_settingsDraft.Value=_settingsDraft.Value with{Rows=v},enabled),
            Field("导入每批最大点数（1–5000）","settings-batch",d.Batch,v=>_settingsDraft.Value=_settingsDraft.Value with{Batch=v},enabled),
            Field("单批写入请求超时（5–120 秒）","settings-write",d.Write,v=>_settingsDraft.Value=_settingsDraft.Value with{Write=v},enabled),
            new Div{Class="row",Children=[ActionButton("settings-save","保存并应用",SaveSettings,enabled&&_settingsWritable.Value,true),
                ActionButton("settings-defaults","恢复默认值",()=>_settingsDraft.Value=new(),enabled),ActionButton("config-back","关闭",ReturnFromConfiguration,enabled)]},
            new Div{Class="status",Children=[new Text(_status.Value)]},
            new Text("关于 InfluxdbManager"){Class="section"},
            new Text(".NET 10 · AwAUI · Windows x64 Native AOT · 开发预览版"),
            new Text("支持 InfluxDB 1.12.x / MiniInflux。首次发布前请在实际 Windows 桌面验收，完整功能及兼容差异见仓库文档。"){Class="note"},
            new Text("连接导入导出仅支持新版格式；不迁移旧 InfluxDBStudio 配置，导入导出不包含认证密钥。"){Class="note"}
        ]};
    }
}
