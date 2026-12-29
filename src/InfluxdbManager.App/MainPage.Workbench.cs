using AwAUI.Controls;
using AwAUI.UI;
using AwAUI.Svg;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private static MenuFlyoutItem MenuAction(string id, string label, Action action, bool enabled = true) =>
        new() { Id = id, IsEnabled = enabled, TextValue = label, Class = "main-menu-item", Children = [new Div { Class = "main-menu-label", Children = [new Text(label)] }], OnClick = _ => action() };

    private static DropDownButton Menu(string id, string label, bool enabled, params Node[] actions) =>
        new() { Id = id, IsEnabled = enabled, MenuAriaLabel = label, Children = [new Text(label)], Items = [..actions] };

    private void OpenConfigurationFromMenu(Action action)
    {
        if (_busy.Value || _mutating.Value || _managementMode.Value || _configurationMode.Value) return;
        action();
    }

    private Node BuildMenuBar()
    {
        bool idle = !_busy.Value && !_mutating.Value && !_managementMode.Value;
        bool query = _queryMode.Value && !_managementMode.Value;
        bool active = _active.Value is not null;
        bool unrestricted = _active.Value is { Profile.Database: null };
        bool database = !string.IsNullOrWhiteSpace(_queryDatabase.Value);
        return new Div { Id = "main-menu", Class = "menu-bar", Children = [
            Menu("menu-file", "文件", !_managementMode.Value,
                MenuAction("menu-new", "新建连接", New, !_mutating.Value),
                MenuAction("menu-connections", "连接管理", BackToConnection, !_mutating.Value),
                MenuAction("configuration-import", "导入连接…", () => OpenConfigurationFromMenu(() => StartArchive(true)), idle && _canSave.Value),
                MenuAction("configuration-export", "导出连接…", () => OpenConfigurationFromMenu(() => StartArchive(false)), idle && _canSave.Value),
                MenuAction("menu-close-session", "关闭当前会话", () => { if (_active.Value is {} s) CloseSession(s); }, active && !_mutating.Value)),
            Menu("menu-connection", "连接", !_managementMode.Value,
                MenuAction("menu-connection-list","管理连接…",ShowConnectionManager,!_mutating.Value&&!_managementMode.Value),
                MenuAction("menu-connection-new","新建连接…",New,!_mutating.Value&&!_managementMode.Value),
                MenuAction("menu-connection-refresh","刷新对象",()=>StartQuery(QueryAction.Databases),idle&&active),
                MenuAction("menu-connection-close","断开当前连接",()=>{if(_active.Value is{} session)CloseSession(session);},active&&!_mutating.Value)),
            Menu("menu-edit", "编辑", query,
                MenuAction("menu-editor-format", "格式化    Ctrl+Shift+F", FormatEditor, idle),
                MenuAction("menu-editor-comment", "注释 / 取消    Ctrl+/", CommentEditor, idle),
                MenuAction("menu-editor-find", "查找 / 替换    Ctrl+F", () => _searchOpen.Value = !_searchOpen.Value, idle),
                MenuAction("menu-editor-undo", "撤销    Ctrl+Z", () => UndoEditor(false), idle),
                MenuAction("menu-editor-redo", "重做    Ctrl+Y", () => UndoEditor(true), idle)),
            Menu("menu-query", "查询", active&&!_managementMode.Value,
                MenuAction("menu-query-new", "新建查询标签页", NewCurrentQueryTab, idle && _active.Value is{} tabSession&&CanAddQueryTab(tabSession)),
                MenuAction("menu-run-current", "执行当前 / 选中    Ctrl+Enter", () => StartStreamQuery(true), idle && query),
                MenuAction("menu-run-all", "执行全部    Ctrl+Shift+Enter", StartStreamQuery, idle && query),
                MenuAction("menu-complete-query", "快速预览（有上限）", StartPreviewQuery, idle && query),
                MenuAction("menu-cancel-query", "停止当前查询", CancelQuery, query && _busy.Value && !_mutating.Value)),
            Menu("menu-database", "数据库", active&&!_managementMode.Value,
                MenuAction("menu-refresh-databases", "刷新数据库", () => StartQuery(QueryAction.Databases), idle),
                MenuAction("menu-create-database", unrestricted?"创建数据库…":"创建数据库…（限定库连接不可用）", OpenCreateDatabase, idle && unrestricted),
                MenuAction("menu-manage-objects", "数据库管理…", OpenManagement, idle),
                MenuAction("menu-search-measurements","查找测量…",OpenCurrentMeasurementSearch,idle&&MeasurementSearchCurrentTarget() is{} search&&CanSearchMeasurement(search)),
                MenuAction("menu-manage-retention", "管理保留策略…", OpenRetentionManagement, idle && database),
                MenuAction("menu-manage-series", "Series 浏览与管理…", () => OpenAdvanced(AdvancedFocus.Series), idle&&database),
                MenuAction("menu-manage-cq", "连续查询…", () => OpenAdvanced(AdvancedFocus.Cq), idle&&database&&unrestricted),
                MenuAction("menu-manage-backfill", "历史回填…", () => OpenAdvanced(AdvancedFocus.Backfill), idle&&database),
                MenuAction("menu-manage-server", _active.Value?.Profile.MiniInflux==true?"命名 Token 管理":"查看用户 / 权限管理", OpenServerAccounts, idle&&unrestricted),
                MenuAction("menu-running", "运行查询", () => { if(_active.Value is{} s) InvokeObjectCommand(new(s),ObjectCommand.Running); }, idle && unrestricted),
                MenuAction("menu-statistics", "服务器统计", () => { if(_active.Value is{} s) InvokeObjectCommand(new(s),ObjectCommand.Statistics); }, idle && unrestricted),
                MenuAction("menu-diagnostics", "服务器诊断", () => { if(_active.Value is{} s) InvokeObjectCommand(new(s),ObjectCommand.Diagnostics); }, idle && unrestricted),
                MenuAction("menu-manage-write", "数据写入 / LP 导入", () => { OpenManagement(); OpenWrite(); }, idle && database)),
            Menu("menu-tools", "设置", !_managementMode.Value,
                MenuAction("configuration-settings", "系统设置…", () => OpenConfigurationFromMenu(OpenSettings), idle)),
            Menu("menu-help", "帮助", !_managementMode.Value,
                MenuAction("menu-about", "关于 InfluxdbManager", () => OpenConfigurationFromMenu(OpenAbout), idle))
        ] };
    }

    private static readonly IReadOnlyDictionary<string,SvgDocument> Glyphs=new Dictionary<string,SvgDocument>(
        new Dictionary<string,string>{
            ["server"]="<rect x='4' y='2' width='16' height='8' rx='1'/><rect x='4' y='14' width='16' height='8' rx='1'/><path d='M7 6h1m3 0h6M7 18h1m3 0h6'/>",
            ["database"]="<ellipse cx='12' cy='5' rx='8' ry='3'/><path d='M4 5v14c0 4 16 4 16 0V5M4 12c0 4 16 4 16 0'/>",
            ["measurement"]="<rect x='3' y='4' width='18' height='16' rx='1'/><path d='M3 10h18M9 10v10m6-10v10M3 15h18'/>",
            ["folder"]="<path d='M3 6h7l2 3h9v11H3Z'/>",
            ["new"]="<rect x='4' y='3' width='16' height='18' rx='1'/><path d='M8 12h8m-4-4v8'/>",
            ["edit"]="<path d='M4 16L16 4l4 4L8 20H4zM13 7l4 4'/>",
            ["copy"]="<rect x='7' y='7' width='13' height='14' rx='1'/><path d='M16 7V3H3v14h4'/>",
            ["delete"]="<path d='M4 6h16M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7'/>",
            ["up"]="<path d='M12 20V4m-6 6 6-6 6 6'/>",
            ["down"]="<path d='M12 4v16m-6-6 6 6 6-6'/>",
            ["refresh"]="<path d='M20 10A8 8 0 1 0 19 17M20 3v7h-7'/>",
            ["connect"]="<path d='M8 3v6m8-6v6M5 9h14v3a7 7 0 0 1-7 7v3M9 9h6'/>",
            ["disconnect"]="<path d='M4 4l16 16M9 3v4m6-4v6h4v3a7 7 0 0 1-2 5M5 9v3a7 7 0 0 0 7 7v3'/>",
            ["query"]="<rect x='3' y='4' width='18' height='16' rx='1'/><path d='m7 8 4 4-4 4m6 0h4'/>",
            ["play"]="<path d='m8 4 13 8-13 8z' fill='currentColor'/>",
            ["stop"]="<rect x='6' y='6' width='12' height='12' rx='1' fill='currentColor'/>",
            ["import"]="<path d='M12 3v13m-5-5 5 5 5-5M4 17v4h16v-4'/>",
            ["export"]="<path d='M12 17V3m-5 5 5-5 5 5M4 17v4h16v-4'/>",
            ["write"]="<path d='M4 4h16v16H4zM8 8h8m-8 4h8m-8 4h5'/>",
            ["users"]="<circle cx='12' cy='7' r='4'/><path d='M5 21v-3a7 7 0 0 1 14 0v3z'/>",
            ["database-new"]="<ellipse cx='10' cy='5' rx='7' ry='3'/><path d='M3 5v13c0 4 14 4 14 0V5M3 12c0 4 14 4 14 0M20 3v6m-3-3h6'/>",
            ["retention"]="<circle cx='12' cy='12' r='9'/><path d='M12 6v6l4 2'/>",
            ["queries"]="<rect x='3' y='5' width='18' height='14' rx='1'/><path d='M7 9h10M7 13h10M7 16h6'/>",
            ["stats"]="<path d='M3 21h18M5 18v-6h3v6m3 0V6h3v12m3 0v-9h3v9'/>",
            ["diagnostics"]="<rect x='3' y='3' width='18' height='18' rx='2'/><path d='m5 12 3 0 2-4 4 8 2-4h3'/>",
            ["cq"]="<ellipse cx='9' cy='7' rx='5' ry='2.5'/><path d='M4 7v8c0 3 10 3 10 0V7m3-2 4 4-4 4m4-4h-5'/>",
            ["backfill"]="<circle cx='12' cy='12' r='9'/><path d='M12 6v6l-4 3M4 4v6h6'/>",
            ["tag"]="<path d='M3 3h9l9 9-9 9-9-9z'/><circle cx='8' cy='8' r='1.5'/>",
            ["tag-values"]="<path d='M3 3h8l7 7-7 7-8-8zM16 14h6m-6 4h6m-9 3h9'/><circle cx='7' cy='7' r='1.5'/>",
            ["series"]="<path d='M4 5h2m4 0h10M4 12h2m4 0h10M4 19h2m4 0h10'/>",
            ["settings"]="<circle cx='12' cy='12' r='3'/><path d='M12 2v3m0 14v3M2 12h3m14 0h3M5 5l2 2m10 10 2 2m0-14-2 2M7 17l-2 2'/><circle cx='12' cy='12' r='7'/>"
        }.ToDictionary(x=>x.Key,x=>SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.65' stroke-linecap='round' stroke-linejoin='round'>"+x.Value+"</svg>")));
    private static Node WorkbenchGlyph(string kind,float size=15)=>
        new AwAUI.UI.Svg(Glyphs[kind]){Width=size,Height=size,Class="workbench-glyph"};
    private static AwAUI.Controls.Button ToolbarAction(string id,string label,string icon,Action action,bool enabled=true,bool accent=false,bool danger=false) =>
        new(){Id=id,IsEnabled=enabled,IsAccent=accent,Class="icon-action"+(danger?" danger-action":""),OnClick=_=>action(),Children=[WorkbenchGlyph(icon),new Text(label)]};

    private static Node IconToolbarAction(string id,string label,string icon,Action action,bool enabled=true)
    {
        var button=new AwAUI.Controls.Button{Id=id,AriaLabel=label,IsEnabled=enabled,Class="toolbar-icon"+(icon=="play"?" toolbar-run-icon":icon=="stop"?" toolbar-stop-icon":""),
            OnClick=_=>action(),Children=[WorkbenchGlyph(icon,18)]};
        return new ToolTip{Content=label,ShowDelay=350,Children=[new Div{Class="toolbar-tip-target",Children=[button]}]};
    }

    private Node BuildWorkbenchToolbar()
    {
        bool idle=!_busy.Value&&!_mutating.Value&&!_managementMode.Value;
        bool active=_queryMode.Value;
        bool query=active&&!_managementMode.Value;
        var target=CurrentTreeTarget();
        var actions=target is null?Array.Empty<ObjectAction>():ObjectActions(target).ToArray();
        bool queryTarget=target is null||ReferenceEquals(target.Session,_active.Value)&&
            (target.Database is null||target.Database==_queryDatabase.Value)&&(target.Measurement is null||target.Measurement==_measurement.Value);
        Node Obj(string id,string label,string icon,ObjectCommand command)=>
            IconToolbarAction(id,label,icon,()=>{if(target is not null)InvokeObjectCommand(target,command);},
                target is not null&&actions.Any(a=>a.Command==command&&a.Enabled));
        // Server-level commands operate on the parent connection, regardless of
        // whether a database or measurement is currently selected.
        Node ServerObj(string id,string label,string icon,ObjectCommand command)
        {
            var parent=target is null?null:new ObjectTarget(target.Session);
            return IconToolbarAction(id,parent?.Session.Profile.Database is not null?label+"（限定库连接不可用）":label,icon,
                ()=>{if(parent is not null)InvokeObjectCommand(parent,command);},
                parent is not null && ObjectActions(parent).Any(a=>a.Command==command&&a.Enabled));
        }
        // The fixed icon groups never jump as selection changes; inapplicable commands
        // are disabled. The full menus and contextual node menus remain keyboard-accessible.
        return new Div{Id="main-toolbar",Class="workbench-toolbar",Children=[
            IconToolbarAction("new","新建连接","new",New,!_mutating.Value&&!_managementMode.Value),
            IconToolbarAction("back","管理连接","connect",ShowConnectionManager,!_mutating.Value&&!_managementMode.Value),
            IconToolbarAction("close-session","断开所选连接","disconnect",()=>{if(target is{} t&&_sessions.Value.Contains(t.Session))CloseSession(t.Session);},target is not null&&!_mutating.Value&&!_managementMode.Value),
            new Div{Class="toolbar-separator"},
            Obj("toolbar-refresh","刷新当前对象","refresh",ObjectCommand.Refresh),
            IconToolbarAction("open-objects-menu","数据库管理…","database",()=>{if(target is{} t&&BindObjectTarget(t))OpenManagement();},target is not null&&idle),
            ServerObj("toolbar-create","创建数据库","database-new",ObjectCommand.CreateDatabase),
            Obj("toolbar-retention","查看保留策略","retention",ObjectCommand.Retention),
            ServerObj("toolbar-users","用户 / 命名 Token","users",ObjectCommand.Users),
            ServerObj("toolbar-running","运行查询","queries",ObjectCommand.Running),
            ServerObj("toolbar-stats","统计信息","stats",ObjectCommand.Statistics),
            ServerObj("toolbar-diagnostics","诊断信息","diagnostics",ObjectCommand.Diagnostics),
            new Div{Class="toolbar-separator"},
            Obj("toolbar-new-query","新建查询","query",ObjectCommand.NewQuery),
            Obj("toolbar-cq","连续查询","cq",ObjectCommand.ContinuousQueries),
            Obj("toolbar-backfill","历史回填","backfill",ObjectCommand.Backfill),
            Obj("toolbar-write","数据写入","write",ObjectCommand.Write),
            new Div{Class="toolbar-separator"},
            Obj("toolbar-tag-keys","标签键","tag",ObjectCommand.TagKeys),
            Obj("toolbar-tag-values","标签值","tag-values",ObjectCommand.TagValues),
            Obj("toolbar-field-keys","字段","measurement",ObjectCommand.FieldKeys),
            Obj("toolbar-series","Series","series",ObjectCommand.Series),
            new Div{Class="toolbar-separator"},
            IconToolbarAction("toolbar-run","执行当前编辑器 (Ctrl+Enter)","play",()=>StartStreamQuery(true),idle&&query&&queryTarget),
            IconToolbarAction("toolbar-stop","停止查询","stop",CancelQuery,query&&_busy.Value&&!_mutating.Value),
            IconToolbarAction("toolbar-settings","设置","settings",()=>OpenConfigurationFromMenu(OpenSettings),idle),
            new Div{Class="dialog-spacer"},
            new Text(target is not null?"对象："+target.Session.Profile.Name+(target.Database is not null?" / "+target.Database:"")+(target.Measurement is not null?" / "+target.Measurement:""):"InfluxDB 1.x / MiniInflux"){Class="note toolbar-context"}
        ]};
    }
}
