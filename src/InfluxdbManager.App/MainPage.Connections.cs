using AwAUI.Controls;
using AwAUI.UI;
using InfluxdbManager.Core;
using TextBoxCtl = AwAUI.Controls.TextBox;
using CheckBoxCtl = AwAUI.Controls.CheckBox;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private enum ConnectionDialog { None, List, Edit }
    private readonly State<ConnectionDialog> _connectionDialog=new(ConnectionDialog.None);
    private WorkspaceSession? _returnSession;
    private sealed record EndpointFields(string Host="localhost",string Port="8086",bool Ssl=false,string Path="",bool FullUrl=false)
    {
        internal static EndpointFields From(string address,bool fullUrl=false)
        {
            if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||
                (uri.Scheme!="http"&&uri.Scheme!="https")||!string.IsNullOrEmpty(uri.UserInfo)||
                !string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment))
                return new(FullUrl:true);
            return new(uri.Host.Trim('[',']'),uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),uri.Scheme=="https",
                uri.AbsolutePath=="/"?"":uri.AbsolutePath,fullUrl || uri.AbsolutePath!="/");
        }
        internal string Address()
        {
            string host=Host.Trim().Trim('[',']');
            if(Uri.CheckHostName(host)==UriHostNameType.Unknown||
               !int.TryParse(Port,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int port)||port<1||port>65535)
                return "";
            string formatted=host.Contains(':')?"["+host+"]":host;
            return (Ssl?"https://":"http://")+formatted+":"+port.ToString(System.Globalization.CultureInfo.InvariantCulture)+Path;
        }
    }
    private readonly State<EndpointFields> _endpoint=new(new());
    private bool HasSavedSelection => _selected.Value is Guid id && _items.Value.Any(x=>x.Id==id);
    private void SyncEndpoint() => _endpoint.Value=EndpointFields.From(_draft.Value.Address);
    private void ChangeEndpoint(Func<EndpointFields,EndpointFields> change)
    {
        if(_busy.Value)return;
        var next=change(_endpoint.Value);
        if(next==_endpoint.Value)return;
        _endpoint.Value=next;
        Change(d=>d with{Address=next.Address(),Password="",AllowHttpAuth=false});
    }
    private void ToggleAddressMode()
    {
        if(_busy.Value)return;
        if(!_endpoint.Value.FullUrl){_endpoint.Value=_endpoint.Value with{FullUrl=true};return;}
        var fields=EndpointFields.From(_draft.Value.Address);
        if(fields.FullUrl){_status.Value="当前完整 URL 包含路径或尚不合法，保留完整地址模式。";return;}
        _endpoint.Value=fields;
    }
    private void SuspendWorkspaceForDialog()
    {
        if(_queryMode.Value)
        {
            _returnSession=_active.Value;
            LeaveWorkspace();
        }
    }
    private void ShowConnectionManager()
    {
        if(_mutating.Value)return;
        SuspendWorkspaceForDialog();
        if(_busy.Value)ClearTest();
        if(_selected.Value is Guid id&&_items.Value.FirstOrDefault(x=>x.Id==id) is{} entry)
            Select(entry);
        else
        {
            ClearTest();_selected.Value=null;_draft.Value=new();_credentialReadFailed=false;SyncEndpoint();
        }
        _connectionDialog.Value=ConnectionDialog.List;
        _status.Value="选择连接后连接、编辑，或新建连接。";
    }
    private void EditSelectedConnection()
    {
        if(_busy.Value||!HasSavedSelection)return;
        _connectionDialog.Value=ConnectionDialog.Edit;
        SyncEndpoint();
        if(_credentialReadFailed)Fail("原认证信息无法解密，请重新输入凭据后保存。");
        else _status.Value="编辑连接设置。保存时密码/Token 使用当前 Windows 用户加密。";
    }
    private void CancelConnectionEdit()
    {
        if(_busy.Value)ClearTest();
        if(_selected.Value is Guid id&&_items.Value.FirstOrDefault(x=>x.Id==id) is{} entry)Select(entry);
        else{ClearTest();_draft.Value=new();_credentialReadFailed=false;_selected.Value=null;SyncEndpoint();}
        _connectionDialog.Value=ConnectionDialog.List;
        _status.Value="已取消编辑，未保存的修改已撤销，恢复原有连接配置。";
    }
    private void CloseConnectionManager()
    {
        if(_mutating.Value)return;
        ClearTest();
        _draft.Value=new();_credentialReadFailed=false;_selected.Value=null;SyncEndpoint();
        _connectionDialog.Value=ConnectionDialog.None;
        var previous=_returnSession;_returnSession=null;
        if(previous is not null&&_sessions.Value.Contains(previous))ActivateSession(previous);
        else _status.Value="连接管理已关闭。";
    }
    private void ConnectSelected()
    {
        if(_busy.Value||!HasSavedSelection||_items.Value.FirstOrDefault(x=>x.Id==_selected.Value) is not{} entry)return;
        // A list selection can connect only the saved profile, never an unsaved edit.
        Select(entry);
        var profile=entry.Profile;
        if((profile.UseToken||!string.IsNullOrEmpty(profile.UserName))&&(entry.ProtectedCredential is null || _credentialReadFailed || (profile.Address.StartsWith("http://",StringComparison.OrdinalIgnoreCase)&&!_draft.Value.AllowHttpAuth)))
        {
            EditSelectedConnection();
            Fail("请输入密码或 Token；HTTP 认证须明确允许。保存后可直接连接。");
            return;
        }
        OpenQuery();
    }
    private Node ConnectionList()
    {
        bool idle=!_busy.Value, selected=HasSavedSelection;
        int at=_items.Value.ToList().FindIndex(x=>x.Id==_selected.Value);
        var rows=new List<Node>();
        rows.Add(new Div {Class="connection-table-head",Children=[
            new Text("名称"){Class="connection-name-col"},new Text("地址"){Class="connection-address-col"},new Text("数据库"){Class="connection-db-col"}
        ]});
        foreach(var entry in _items.Value)
        {
            bool chosen=entry.Id==_selected.Value;
            var row=ActionButton("profile-"+entry.Id.ToString("N"),"",()=>Select(entry),idle,chosen);
            row.Class=chosen?"connection-table-row connection-row-selected":"connection-table-row";
            row.Children=[
                new Div{Class="connection-name-col connection-name-cell",Children=[WorkbenchGlyph("server"),new Text(entry.Profile.Name)]},
                new Text(entry.Profile.Address){Class="connection-address-col"},
                new Text(entry.Profile.Database??"全部"){Class="connection-db-col"}
            ];
            rows.Add(new Div{Class="connection-table-item",OnDoubleClick=_=>{if(idle){Select(entry);ConnectSelected();}},Children=[row]});
        }
        if(_items.Value.Count==0)rows.Add(new Div{Class="connection-empty",Children=[new Text("没有已保存的连接"){Class="section"}]});
        return new Div{Id="connection-list-dialog",Class="connection-dialog-body",Children=[
            new Div{Class="dialog-toolbar",Children=[
                ToolbarAction("manager-new","新建","new",New,!_mutating.Value),
                ToolbarAction("manager-edit","编辑","edit",EditSelectedConnection,idle&&selected),
                ToolbarAction("copy","复制","copy",Copy,idle&&selected),
                ToolbarAction("delete","删除","delete",Remove,idle&&selected&&_canSave.Value,danger:true),
                ToolbarAction("up","上移","up",()=>Move(-1),idle&&at>0&&_canSave.Value),
                ToolbarAction("down","下移","down",()=>Move(1),idle&&at>=0&&at+1<_items.Value.Count&&_canSave.Value)
            ]},
            DialogScroll(new Div{Id="saved-connections-table",Class="connection-table",Children=[..rows]},_connectionListScroll,"connection-list-scrollbar"),
            new Text($"{_items.Value.Count} 个已保存连接"){Class="note"},
            new Text(_status.Value){Class="dialog-status"+(_status.Failed.Value?" status-error":"")},
            new Div{Class="dialog-footer",Children=[
                ToolbarAction("manager-import","导入","import",()=>StartArchive(true),idle&&_canSave.Value),
                ToolbarAction("manager-export","导出","export",()=>StartArchive(false),idle&&_canSave.Value),
                new Div{Class="dialog-spacer"},
                ActionButton("open-query","连接",ConnectSelected,idle&&selected,true)
            ]}
        ]};
    }
    private static Node FormRow(string label,Node value) => new Div{Class="connection-form-row",Children=[new Text(label){Class="connection-form-label"},value]};
    private static TextBoxCtl FormInput(string id,string label,string value,Action<string> changed,bool enabled,bool password=false,string? watermark=null) =>
        new(){Id=id,AriaLabel=label,Text=value,TextChanged=changed,IsEnabled=enabled,IsPassword=password,Watermark=watermark,Class="connection-form-input"};
    private Node ConnectionEditor()
    {
        var d=_draft.Value;var ep=_endpoint.Value;bool idle=!_busy.Value;
        Node endpoint=ep.FullUrl
            ? FormInput("address","完整服务 URL",d.Address,v=>Change(x=>x with{Address=v,Password="",AllowHttpAuth=false}),idle,watermark:"https://host:8086/proxy")
            : new Div{Class="endpoint-row",Children=[
                FormInput("host","主机地址",ep.Host,v=>ChangeEndpoint(x=>x with{Host=v}),idle,watermark:"localhost"),
                new Text(":"),
                new TextBoxCtl{Id="port",AriaLabel="端口",Text=ep.Port,TextChanged=v=>ChangeEndpoint(x=>x with{Port=v}),IsEnabled=idle,Style="width:85px;"},
                new CheckBoxCtl{Id="use-ssl",IsChecked=ep.Ssl,IsEnabled=idle,IsCheckedChanged=v=>ChangeEndpoint(x=>x with{Ssl=v==true}),Children=[new Text("SSL")]}
            ]};
        return new Div{Id="connection-edit-dialog",Class="connection-dialog-body",Children=[
            DialogScroll(new Div{Class="connection-form",Children=[
                FormRow("连接名称",FormInput("name","连接名称",d.Name,v=>Change(x=>x with{Name=v}),idle,watermark:"例如 Local")),
                FormRow("服务地址",endpoint),
                FormRow("",new Div{Class="endpoint-help",Children=[
                    ActionButton("address-mode",ep.FullUrl?"使用主机 / 端口":"完整 URL / 反向代理",ToggleAddressMode,idle)
                ]}),
                FormRow("限定数据库",FormInput("database","限定数据库（可选）",d.Database,v=>Change(x=>x with{Database=v}),idle,watermark:"留空：全部数据库及服务器管理")),
                FormRow("",new Text("填写后仅访问该库；创建数据库、用户管理等需留空。"){Class="note"}),
                FormRow("用户名",FormInput("user","用户名",d.User,v=>Change(x=>x with{User=v,Password="",AllowHttpAuth=false}),idle&&!d.UseToken)),
                FormRow(d.UseToken?"Token":"密码",FormInput("password",d.UseToken?"Token":"密码",d.Password,v=>Change(x=>x with{Password=v}),idle,true,watermark:"保存时本机加密")),
                FormRow("后端",new Div{Class="row",Children=[
                    new CheckBoxCtl{Id="mini-backend",IsChecked=d.MiniInflux,IsEnabled=idle&&!d.UseToken,IsCheckedChanged=v=>Change(x=>x with{MiniInflux=v==true,Password="",AllowHttpAuth=false}),Children=[new Text("MiniInflux")]},
                    new CheckBoxCtl{Id="token-auth",IsChecked=d.UseToken,IsEnabled=idle,IsCheckedChanged=v=>Change(x=>x with{UseToken=v==true,MiniInflux=v==true||x.MiniInflux,User="",Password="",AllowHttpAuth=false}),Children=[new Text("命名 Token (Bearer)")]}
                ]}),
                FormRow("安全",new CheckBoxCtl{Id="allow-http-auth",IsChecked=d.AllowHttpAuth,IsEnabled=idle&&d.Address.StartsWith("http://",StringComparison.OrdinalIgnoreCase),IsCheckedChanged=v=>Change(x=>x with{AllowHttpAuth=v==true}),Children=[new Text("明确允许 HTTP 明文认证（不推荐）")]}),
                new Text(_status.Value){Class="dialog-status"+(_status.Failed.Value?" status-error":"")},
                _databases.Value.Count>0?DialogScroll(new Div{Class="connection-preview",Children=[new Text("数据库预览"){Class="note"},.._databases.Value.Take(200).Select(x=>(Node)new Text(x))]},_dialogPreviewScroll,"connection-preview-scrollbar",65):new Div{Style="display:none;"}
            ]},_connectionEditScroll,"connection-edit-scrollbar"),
            new Div{Class="dialog-footer",Children=[
                ActionButton("test","测试",StartTest,idle),
                ActionButton("ping","Ping",StartPing,idle),
                ActionButton("cancel","停止",()=>{ClearTest();_status.Value="已取消。";},!idle),
                new Div{Class="dialog-spacer"},
                ActionButton("save","保存",Save,idle&&_canSave.Value,true),
                ActionButton("open-query","连接",OpenQuery,idle)
            ]}
        ]};
    }
    private Node BuildConnectionDialog()
    {
        var mode=_connectionDialog.Value;
        bool editing=mode==ConnectionDialog.Edit;
        return new ResizableDialog{DialogId="connection-dialog",Title=editing?HasSavedSelection?"连接设置 · 编辑":"连接设置 · 新建":"管理 InfluxDB 连接",
            Open=mode!=ConnectionDialog.None&&!_configurationMode.Value,CanClose=!_mutating.Value,DefaultWidth=700,DefaultHeight=editing?620:460,
            CloseId=editing?"editor-cancel":"manager-close",
            CloseRequested=()=>{if(_connectionDialog.Value!=ConnectionDialog.None){if(editing)CancelConnectionEdit();else CloseConnectionManager();}},
            Children=[editing?ConnectionEditor():ConnectionList()]};
    }
}
