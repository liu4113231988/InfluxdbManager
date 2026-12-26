using AwAUI.Controls;
using AwAUI.UI;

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
        if (_queryMode.Value) BackToConnection();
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
                MenuAction("menu-connections", "连接管理", BackToConnection, active && !_mutating.Value),
                MenuAction("configuration-import", "导入连接…", () => OpenConfigurationFromMenu(() => StartArchive(true)), idle && _canSave.Value),
                MenuAction("configuration-export", "导出连接…", () => OpenConfigurationFromMenu(() => StartArchive(false)), idle && _canSave.Value),
                MenuAction("menu-close-session", "关闭当前会话", () => { if (_active.Value is {} s) CloseSession(s); }, active && !_mutating.Value)),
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
            Menu("menu-tools", "工具", true,
                MenuAction("configuration-settings", "系统设置…", () => OpenConfigurationFromMenu(OpenSettings), idle)),
            Menu("menu-help", "帮助", true,
                MenuAction("menu-about", "关于 InfluxdbManager", () => OpenConfigurationFromMenu(OpenSettings), idle)),
            new Text("InfluxdbManager") { Class = "brand" }
        ] };
    }
}
