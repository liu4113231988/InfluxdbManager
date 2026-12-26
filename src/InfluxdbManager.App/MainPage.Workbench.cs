using AwAUI.Controls;
using AwAUI.UI;
using AwAUI.Svg;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private static MenuFlyoutItem MenuAction(string id, string label, Action action, bool enabled = true) =>
        new() { Id = id, IsEnabled = enabled, TextValue = label, Children = [new Text(label)], OnClick = _ => action() };

    private static DropDownButton Menu(string id, string label, bool enabled, params Node[] actions) =>
        new() { Id = id, IsEnabled = enabled, MenuAriaLabel = label, Children = [new Text(label)], Items = [..actions] };

    private void OpenConfigurationFromMenu(Action action)
    {
        if (_busy.Value || _mutating.Value) return;
        SuspendWorkspaceForDialog();
        _connectionDialog.Value=ConnectionDialog.None;
        action();
    }

    private Node BuildMenuBar()
    {
        bool idle = !_busy.Value && !_mutating.Value;
        bool query = _queryMode.Value && !_managementMode.Value;
        bool active = _active.Value is not null;
        bool database = !string.IsNullOrWhiteSpace(_queryDatabase.Value);
        return new Div { Id = "main-menu", Class = "menu-bar", Children = [
            Menu("menu-file", "文件", true,
                MenuAction("menu-new", "新建连接", New, !_mutating.Value),
                MenuAction("menu-connections", "连接管理", BackToConnection, !_mutating.Value),
                MenuAction("configuration-import", "导入连接…", () => OpenConfigurationFromMenu(() => StartArchive(true)), idle && _canSave.Value),
                MenuAction("configuration-export", "导出连接…", () => OpenConfigurationFromMenu(() => StartArchive(false)), idle && _canSave.Value),
                MenuAction("menu-close-session", "关闭当前会话", () => { if (_active.Value is {} s) CloseSession(s); }, active && !_mutating.Value)),
            Menu("menu-connection", "连接", true,
                MenuAction("menu-connection-list","管理连接…",ShowConnectionManager,!_mutating.Value),
                MenuAction("menu-connection-new","新建连接…",New,!_mutating.Value),
                MenuAction("menu-connection-refresh","刷新对象",()=>StartQuery(QueryAction.Databases),idle&&active),
                MenuAction("menu-connection-close","断开当前连接",()=>{if(_active.Value is{} session)CloseSession(session);},active&&!_mutating.Value)),
            Menu("menu-edit", "编辑", query,
                MenuAction("menu-editor-format", "格式化    Ctrl+Shift+F", FormatEditor, idle),
                MenuAction("menu-editor-comment", "注释 / 取消    Ctrl+/", CommentEditor, idle),
                MenuAction("menu-editor-find", "查找 / 替换    Ctrl+F", () => _searchOpen.Value = !_searchOpen.Value, idle),
                MenuAction("menu-editor-undo", "撤销    Ctrl+Z", () => UndoEditor(false), idle),
                MenuAction("menu-editor-redo", "重做    Ctrl+Y", () => UndoEditor(true), idle)),
            Menu("menu-query", "查询", active,
                MenuAction("menu-return-query", "查询工作台", () => { if (idle) ResetManagement(); }, idle && _managementMode.Value),
                MenuAction("menu-run-current", "执行当前 / 选中    Ctrl+Enter", () => StartStreamQuery(true), idle && query),
                MenuAction("menu-run-all", "执行全部    Ctrl+Shift+Enter", StartStreamQuery, idle && query),
                MenuAction("menu-complete-query", "完整读取到磁盘", StartDiskQuery, idle && query),
                MenuAction("menu-cancel-query", "停止当前查询", CancelQuery, query && _busy.Value && !_mutating.Value)),
            Menu("menu-database", "数据库", active,
                MenuAction("menu-refresh-databases", "刷新数据库", () => StartQuery(QueryAction.Databases), idle),
                MenuAction("menu-manage-objects", "数据库与保留策略", OpenManagement, idle),
                MenuAction("menu-manage-advanced", "Series / CQ / 回填", () => { OpenManagement(); ClearAdvancedResults(); _advancedMode.Value=true; }, idle),
                MenuAction("menu-manage-server", "用户权限 / 服务器运维", () => { OpenManagement(); ResetServer(); _serverMode.Value=true; }, idle),
                MenuAction("menu-manage-write", "数据写入 / LP 导入", () => { OpenManagement(); OpenWrite(); }, idle && database)),
            Menu("menu-tools", "设置", true,
                MenuAction("configuration-settings", "系统设置…", () => OpenConfigurationFromMenu(OpenSettings), idle)),
            Menu("menu-help", "帮助", true,
                MenuAction("menu-about", "关于 InfluxdbManager", () => OpenConfigurationFromMenu(OpenSettings), idle))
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
            ["settings"]="<circle cx='12' cy='12' r='3'/><path d='M12 2v3m0 14v3M2 12h3m14 0h3M5 5l2 2m10 10 2 2m0-14-2 2M7 17l-2 2'/><circle cx='12' cy='12' r='7'/>"
        }.ToDictionary(x=>x.Key,x=>SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.65' stroke-linecap='round' stroke-linejoin='round'>"+x.Value+"</svg>")));
    private static Node WorkbenchGlyph(string kind,float size=15)=>
        new AwAUI.UI.Svg(Glyphs[kind]){Width=size,Height=size,Class="workbench-glyph"};
    private static AwAUI.Controls.Button ToolbarAction(string id,string label,string icon,Action action,bool enabled=true,bool accent=false) =>
        new(){Id=id,IsEnabled=enabled,IsAccent=accent,Class="icon-action",OnClick=_=>action(),Children=[WorkbenchGlyph(icon),new Text(label)]};

    private Node BuildWorkbenchToolbar()
    {
        bool idle=!_busy.Value&&!_mutating.Value;
        bool active=_queryMode.Value;
        bool query=active&&!_managementMode.Value;
        return new Div{Class="workbench-toolbar",Children=[
            ToolbarAction("new","新建","new",New,!_mutating.Value),
            ToolbarAction("back","连接管理","connect",ShowConnectionManager,!_mutating.Value),
            ToolbarAction("close-session","断开","disconnect",()=>{if(_active.Value is{} session)CloseSession(session);},active&&!_mutating.Value),
            new Div{Class="toolbar-separator"},
            ToolbarAction("toolbar-refresh","刷新","refresh",()=>StartQuery(QueryAction.Databases),idle&&active),
            ToolbarAction("open-objects-menu",_managementMode.Value?"查询":"对象管理",_managementMode.Value?"query":"database",()=>{if(_managementMode.Value)ResetManagement();else OpenManagement();},active&&idle),
            ToolbarAction("toolbar-write","写入","write",()=>{OpenManagement();OpenWrite();},idle&&active&&!string.IsNullOrWhiteSpace(_queryDatabase.Value)),
            ToolbarAction("toolbar-users","权限 / 运维","users",()=>{OpenManagement();ResetServer();_serverMode.Value=true;},idle&&active),
            new Div{Class="toolbar-separator"},
            ToolbarAction("toolbar-run","执行","play",()=>StartStreamQuery(true),idle&&query),
            ToolbarAction("toolbar-stop","停止","stop",CancelQuery,query&&_busy.Value&&!_mutating.Value),
            ToolbarAction("toolbar-settings","设置","settings",()=>OpenConfigurationFromMenu(OpenSettings),idle),
            new Div{Class="dialog-spacer"},
            new Text(active?(_active.Value?.Profile.Name+" / "+(string.IsNullOrEmpty(_queryDatabase.Value)?"未选数据库":_queryDatabase.Value)):"InfluxDB 1.x / MiniInflux"){Class="note"}
        ]};
    }
}
