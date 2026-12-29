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
    private readonly State<bool> _aboutMode=new(false);
    private readonly State<string> _settingsNotice=new("");
    private readonly ScrollController _configurationScroll=DialogController(),_importScroll=DialogController();
    private readonly State<ConnectionMergePlan?> _importPlan=new((ConnectionMergePlan?)null);
    private string _settingsRevision="";
    private sealed record SettingsDraft(UiTheme Theme=UiTheme.System,string Metadata="15",string Full="10",string Batch="1000",string Write="60",ResultTimeMode TimeMode=ResultTimeMode.Raw)
    {
        internal static SettingsDraft From(ManagerSettings s)=>new(s.Theme,s.MetadataTimeoutSeconds.ToString(),s.FullQueryMinutes.ToString(),s.WriteBatchPoints.ToString(),s.WriteTimeoutSeconds.ToString(),s.TimeMode);
        internal ManagerSettings Value()=>new(Theme,int.Parse(Metadata,NumberStyles.None,CultureInfo.InvariantCulture),int.Parse(Full,NumberStyles.None,CultureInfo.InvariantCulture),
            25,int.Parse(Batch,NumberStyles.None,CultureInfo.InvariantCulture),int.Parse(Write,NumberStyles.None,CultureInfo.InvariantCulture),TimeMode);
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
        if(_busy.Value||_mutating.Value||_managementMode.Value)return;
        _configurationScroll.JumpTo(0,0);_settingsNotice.Value=_settingsWritable.Value?"":"设置文件异常，无法保存。";
        _aboutMode.Value=false;_importPlan.Value=null;_settingsDraft.Value=SettingsDraft.From(_settings.Value);_configurationMode.Value=true;
    }
    private void SaveSettings()
    {
        if(_busy.Value||!_settingsWritable.Value)return;
        try
        {
            var s=_settingsDraft.Value.Value();s.Validate();
            var snapshot=_settingsStore.Save(s,_settingsRevision);
            _settingsRevision=snapshot.Revision;_settings.Value=snapshot.Settings;
            _settingsNotice.Value="设置已保存。连接元数据超时在重新打开查询会话后生效。";ApplyTheme();
        }
        catch(InvalidOperationException){_settingsNotice.Value="其他进程已修改设置，请重启加载，未覆盖。";}
        catch(Exception ex) when(ex is FormatException or OverflowException or ArgumentException){_settingsNotice.Value="设置范围无效，请检查各项数值。";}
        catch{_settingsNotice.Value="设置保存失败，原文件保留。";}
    }
    private void OpenAbout()
    {
        if(_busy.Value||_mutating.Value||_managementMode.Value)return;
        _configurationScroll.JumpTo(0,0);_importPlan.Value=null;_aboutMode.Value=true;_configurationMode.Value=true;
    }
    private void ResetConfiguration(){_configurationMode.Value=false;_aboutMode.Value=false;_importPlan.Value=null;}
    private void CloseConfiguration()
    {
        if(_busy.Value)
        {
            InvalidateRequest();_busy.Value=false;
            _status.Value="已取消文件操作。";
        }
        ReturnFromConfiguration();
    }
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
        if(_busy.Value||_mutating.Value||_managementMode.Value||!_canSave.Value)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        var provider=Root?.Platform.Files;
        if(_localPicker is null&&provider?.IsSupported!=true){_status.Value="文件选择器不可用。";return;}
        ResetConfiguration();_configurationScroll.JumpTo(0,0);_importScroll.JumpTo(0,0);InvalidateRequest();var source=new CancellationTokenSource();_request=source;_busy.Value=true;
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
                plan=ConnectionArchive.Plan(snapshot,profiles);status=$"导入预览：新增 {plan.Added.Count}，重复跳过 {plan.Skipped}，同名重命名 {plan.Renamed}。"+(plan.Added.Count==0?"没有新增连接。":"尚未保存。");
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
    private Node BuildConfigurationDialog()
    {
        if(!_configurationMode.Value)return new Div{Style="display:none;"};
        bool about=_aboutMode.Value, busy=_busy.Value;
        var plan=_importPlan.Value;bool noAction=about||busy||plan is {Added.Count:0};
        return new ResizableDialog{DialogId="configuration-dialog",
            Title=about?"关于 InfluxdbManager":plan is not null?"连接导入预览":busy?"连接文件操作":"系统设置",
            CloseId="config-back",CloseRequested=CloseConfiguration,DefaultWidth=about?480:620,DefaultHeight=about?320:570,
            Children=[new Div{Class="management-dialog-body",Children=[
                DialogScroll((Div)BuildConfigurationPanel(),_configurationScroll,"configuration-scroll"),
                new Div{Class="management-footer",Children=[
                    new Div{Class="dialog-spacer"},
                    ..(noAction?Array.Empty<Node>():plan is not null?
                        new Node[]{ActionButton("config-import-confirm","确认合并",()=>ConfirmImport(plan),true,true)}:
                        new Node[]{ActionButton("settings-defaults","恢复默认值",()=>_settingsDraft.Value=new()),
                            ActionButton("settings-save","保存并应用",SaveSettings,_settingsWritable.Value,true)})
                ],Style=noAction?"display:none;":null}
            ]}]};
    }
    private Node BuildConfigurationPanel()
    {
        if(_busy.Value)return new Div{Class="panel",Children=[new Text(_status.Value){Class="status"+(_status.Failed.Value?" status-error":"")}]};
        if(_aboutMode.Value)return new Div{Class="panel about-panel",Children=[
            new Div{Class="about-brand",Children=[WorkbenchGlyph("database",32),
                new Div{Class="about-identity",Children=[
                    new Text("InfluxdbManager"){Class="about-name"},
                    new Text(ManagerApplication.VersionLabel){Class="about-version"}]}]},
            new Text("InfluxDB 1.x / MiniInflux 数据库管理工具"){Class="note"},
            new Div{Class="about-facts",Children=[
                new Div{Class="about-fact",Children=[new Text("运行平台"){Class="note"},new Text("Windows x64 · Native AOT")]},
                new Div{Class="about-fact",Children=[new Text("开发框架"){Class="note"},new Text(".NET 10 · AwAUI")]},
                new Div{Class="about-fact",Children=[new Text("查询语言"){Class="note"},new Text("InfluxQL")]}
            ]}
        ]};
        if(_importPlan.Value is{} plan)
            return new Div{Class="panel",Children=[
                new Text(_status.Value){Class="status"+(_status.Failed.Value?" status-error":"")},
                new Text("只合并新增；相同项跳过、同名不同配置自动重命名，不替换已有连接。"){Class="note"},
                plan.Added.Count==0?new Div{Style="display:none;"}:DialogScroll(new Div{Id="configuration-import-lines",Class="database-list",Children=[..plan.Added.Select(x=>(Node)new Text(x))]},_importScroll,"configuration-import-list",110)
            ]};
        var d=_settingsDraft.Value;
        return new Div{Class="panel settings-panel",Children=[
            new Text("外观与显示"){Class="settings-section"},
            new Div{Class="row",Children=[..Enum.GetValues<UiTheme>().Select(theme=>(Node)ActionButton("settings-theme-"+theme,theme==UiTheme.Light?"浅色":theme==UiTheme.Dark?"深色":"跟随系统",()=>_settingsDraft.Value=_settingsDraft.Value with{Theme=theme},true,d.Theme==theme))]},
            new Text("时间列默认显示（原始值复制/导出不改变）"){Class="note"},
            new Div{Class="row",Children=[..Enum.GetValues<ResultTimeMode>().Select(mode=>(Node)ActionButton("settings-time-"+mode,TimeModeLabel(mode),()=>_settingsDraft.Value=_settingsDraft.Value with{TimeMode=mode},true,d.TimeMode==mode))]},
            new Text("查询与连接"){Class="settings-section"},
            new Div{Class="settings-pair",Children=[
                Field("元数据与普通查询超时（秒）","settings-metadata",d.Metadata,v=>_settingsDraft.Value=_settingsDraft.Value with{Metadata=v},true),
                Field("完整查询/导出超时（分钟）","settings-full",d.Full,v=>_settingsDraft.Value=_settingsDraft.Value with{Full=v},true)
            ]},
            new Text("写入与导入"){Class="settings-section"},
            new Div{Class="settings-pair",Children=[
                Field("导入每批最大点数","settings-batch",d.Batch,v=>_settingsDraft.Value=_settingsDraft.Value with{Batch=v},true),
                Field("单批写入超时（秒）","settings-write",d.Write,v=>_settingsDraft.Value=_settingsDraft.Value with{Write=v},true)
            ]},
            new Text("超时：5–120 秒 / 1–30 分钟；每批 1–5000 点。"){Class="note"},
            new Div{Class="dialog-status",Style=_settingsNotice.Value.Length==0?"display:none;":null,Children=[new Text(_settingsNotice.Value)]}
        ]};
    }
}
