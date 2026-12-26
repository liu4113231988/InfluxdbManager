using AwAUI.UI;
using AwAUI.Threading;
using InfluxdbManager.Core;
using ButtonCtl = AwAUI.Controls.Button;
using TextBoxCtl = AwAUI.Controls.TextBox;
using CheckBoxCtl = AwAUI.Controls.CheckBox;

namespace InfluxdbManager.App;

internal sealed class MainPage : Component
{
    private sealed record Draft(string Name = "", string Address = "http://localhost:8086",
        string Database = "", string User = "", string Password = "", bool AllowHttpAuth = false)
    {
        public ConnectionProfile Profile() => new(Name.Trim(), Address.Trim(),
            string.IsNullOrWhiteSpace(Database) ? null : Database, string.IsNullOrEmpty(User) ? null : User);
    }

    private readonly ConnectionStore _store;

    internal MainPage(ConnectionStore? store = null) => _store = store ?? ConnectionStore.ForCurrentUser();
    private readonly State<IReadOnlyList<SavedConnection>> _items = new(Array.Empty<SavedConnection>());
    private readonly State<Draft> _draft = new(new Draft());
    private readonly State<Guid?> _selected = new((Guid?)null);
    private readonly State<bool> _canSave = new(false);
    private readonly State<bool> _busy = new(false);
    private readonly State<bool> _confirmDelete = new(false);
    private readonly State<string> _status = new("请选择或新建一个连接。");
    private readonly State<IReadOnlyList<string>> _databases = new(Array.Empty<string>());
    private readonly State<bool> _queryMode = new(false);
    private readonly State<string> _queryDatabase = new("");
    private readonly State<string> _measurement = new("");
    private readonly State<IReadOnlyList<string>> _measurements = new(Array.Empty<string>());
    private readonly State<QueryResultPage?> _result = new((QueryResultPage?)null);
    private readonly State<int> _rowOffset = new(0);
    private readonly State<int> _columnOffset = new(0);
    private readonly State<(int Row, int Col)?> _cell = new(((int Row, int Col)?)null);
    private const int RowWindow = 25, ColumnWindow = 6;
    private string _revision = "";
    private CancellationTokenSource? _request;
    private long _generation;

    protected override void OnMount()
    {
        try
        {
            var snapshot = _store.Load();
            _revision = snapshot.Revision;
            _items.Value = snapshot.Items;
            _canSave.Value = true;
        }
        catch
        {
            _status.Value = "连接配置读取失败。为保护原文件，本次不允许保存或删除，可测试临时连接。";
        }
    }

    protected override void OnUnmount() => InvalidateRequest();

    private void InvalidateRequest()
    {
        _generation++;
        var pending = _request;
        _request = null;
        try { pending?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ClearTest()
    {
        InvalidateRequest();
        _busy.Value = false;
        _databases.Value = Array.Empty<string>();
        _confirmDelete.Value = false;
        _measurements.Value = Array.Empty<string>();
        ResetResult();
    }

    private void ResetResult()
    {
        _result.Value = null;
        _rowOffset.Value = _columnOffset.Value = 0;
        _cell.Value = null;
    }

    private void New()
    {
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = null;
        _draft.Value = new Draft();
        _status.Value = "填写连接信息后保存或测试。";
    }

    private void Select(SavedConnection entry)
    {
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = entry.Id;
        var p = entry.Profile;
        _draft.Value = new Draft(p.Name, p.Address, p.Database ?? "", p.UserName ?? "");
        _status.Value = "已选择连接。密码仅用于本次测试，不会写入配置。";
    }

    private void Change(Func<Draft, Draft> update)
    {
        if (_busy.Value) return;
        var current = _draft.Value;
        var next = update(current);
        if (next == current) return;
        ClearTest();
        _draft.Value = next;
        _status.Value = "连接信息已修改，测试结果已清除。";
    }

    private void Copy()
    {
        if (_selected.Value is null) return;
        var current = _draft.Value;
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = null;
        _draft.Value = current with { Name = current.Name + " 副本", Password = "", AllowHttpAuth = false };
        _status.Value = "已复制为未保存的新连接。";
    }

    private bool Persist(IEnumerable<SavedConnection> next)
    {
        if (!_canSave.Value) return false;
        try
        {
            var snapshot = _store.Save(next, _revision);
            _revision = snapshot.Revision;
            _items.Value = snapshot.Items;
            return true;
        }
        catch (ArgumentException) { _status.Value = "连接地址或名称无效，请检查 HTTP(S) 地址与字段。"; }
        catch (InvalidDataException) { _status.Value = "名称重复、字段无效或连接数量超出限制。"; }
        catch (InvalidOperationException) { _status.Value = "配置在其他进程中已改变，请重启后再修改。"; }
        catch { _status.Value = "保存失败，原有配置未被替换。请检查磁盘或文件权限。"; }
        return false;
    }

    private void Save()
    {
        if (_busy.Value || !_canSave.Value) return;
        ClearTest();
        var id = _selected.Value ?? Guid.NewGuid();
        var profile = _draft.Value.Profile();
        var next = _items.Value.ToList();
        var at = next.FindIndex(x => x.Id == id);
        if (at < 0) next.Add(new(id, profile)); else next[at] = new(id, profile);
        if (!Persist(next)) return;
        _selected.Value = id;
        _draft.Value = _draft.Value with { Name = profile.Name, Address = profile.Address };
        _status.Value = "连接已保存（密码未保存）。";
    }

    private void Remove()
    {
        if (_selected.Value is not Guid id || !_canSave.Value || _busy.Value) return;
        if (!_confirmDelete.Value)
        {
            _confirmDelete.Value = true;
            _status.Value = "再次点击确认删除，仅删除本地连接配置，不会删除数据库。";
            return;
        }
        ClearTest();
        if (!Persist(_items.Value.Where(x => x.Id != id))) return;
        New();
        _status.Value = "本地连接配置已删除。";
    }

    private void Move(int direction)
    {
        if (_selected.Value is not Guid id || !_canSave.Value || _busy.Value) return;
        var list = _items.Value.ToList();
        int at = list.FindIndex(x => x.Id == id);
        int to = at + direction;
        if (at < 0 || to < 0 || to >= list.Count) return;
        ClearTest();
        (list[at], list[to]) = (list[to], list[at]);
        if (Persist(list)) _status.Value = "连接排序已保存。";
    }

    private void StartTest()
    {
        if (_busy.Value) return;
        ClearTest();
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { _status.Value = "UI 调度器不可用。"; return; }
        var draft = _draft.Value;
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        _busy.Value = true;
        _status.Value = "正在 Ping 并验证数据库元数据权限…";
        _ = TestAsync(draft, source, generation, dispatcher);
    }

    private async Task TestAsync(Draft draft, CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        string status;
        IReadOnlyList<string> names = Array.Empty<string>();
        try
        {
            using var client = new InfluxHttpClient(draft.Profile(), draft.Password, draft.AllowHttpAuth);
            var ping = await client.PingAsync(source.Token).ConfigureAwait(false);
            var pingText = $"Ping {ping.Latency.TotalMilliseconds:F0} ms · 版本 {ping.Version ?? "未知"}";
            if (string.IsNullOrWhiteSpace(draft.Database))
            {
                var all = await client.ListDatabasesAsync(source.Token).ConfigureAwait(false);
                names = all.Take(200).ToArray();
                status = $"{pingText} · 成功获取 {all.Count} 个数据库" + (all.Count > 200 ? "（预览前 200 个）" : "");
            }
            else
            {
                await client.ProbeConfiguredDatabaseAsync(source.Token).ConfigureAwait(false);
                names = [draft.Database];
                status = $"{pingText} · 指定库只读元数据请求通过（未枚举其他库）";
            }
        }
        catch (OperationCanceledException) { status = "已取消。"; }
        catch (InfluxClientException ex)
        {
            status = ex.Failure switch
            {
                InfluxFailure.HttpStatus when (int?)ex.StatusCode is 401 or 403 =>
                    "认证失败或没有元数据访问权限（HTTP " + (int?)ex.StatusCode + "）。",
                InfluxFailure.HttpStatus => "服务器返回 HTTP " + (int?)ex.StatusCode + "。",
                InfluxFailure.Timeout => "连接超时，请检查地址与网络。",
                InfluxFailure.Network => "网络或 TLS 验证失败。",
                InfluxFailure.ResponseTooLarge => "元数据超过响应上限。",
                InfluxFailure.ServerError => "服务器拒绝元数据请求，请检查库名和权限。",
                _ => "服务器响应格式不符合 InfluxDB 1.x。"
            };
        }
        catch (ArgumentException) { status = "连接地址、用户名或认证方式无效。HTTP 认证需显式允许。"; }
        catch { status = "连接测试失败。"; }
        finally { source.Dispose(); }

        // All completion and generation checks take place on the owning UI thread.
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation) return;
                _request = null;
                _busy.Value = false;
                _status.Value = status;
                _databases.Value = names;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OpenQuery()
    {
        ClearTest();
        _queryMode.Value = true;
        _queryDatabase.Value = _draft.Value.Database;
        _measurement.Value = "";
        _status.Value = "请选择数据库与测点。当前仅支持只读预览，最多 200 行。";
    }

    private void BackToConnection()
    {
        ClearTest();
        _queryMode.Value = false;
        _status.Value = "返回连接编辑。";
    }

    private void SetQueryDatabase(string database)
    {
        if (_busy.Value || database == _queryDatabase.Value) return;
        ClearTest();
        _queryDatabase.Value = database;
        _measurement.Value = "";
        _status.Value = "数据库已切换，旧结果已清除。";
    }

    private void SetMeasurement(string measurement)
    {
        if (_busy.Value || measurement == _measurement.Value) return;
        InvalidateRequest();
        ResetResult();
        _measurement.Value = measurement;
        _status.Value = "测点已切换，旧结果已清除。";
    }

    private void StartQuery(bool listMeasurements)
    {
        if (_busy.Value) return;
        InvalidateRequest();
        ResetResult();
        if (listMeasurements) _measurements.Value = Array.Empty<string>();
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { _status.Value = "UI 调度器不可用。"; return; }
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        _busy.Value = true;
        _status.Value = listMeasurements ? "正在加载测点…" : "正在读取最新 200 行…";
        _ = QueryAsync(_draft.Value, _queryDatabase.Value, _measurement.Value, listMeasurements, source, generation, dispatcher);
    }

    private async Task QueryAsync(Draft draft, string db, string measurement, bool list,
        CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        string status;
        IReadOnlyList<string>? names = null;
        QueryResultPage? page = null;
        try
        {
            using var client = new InfluxHttpClient(draft.Profile(), draft.Password, draft.AllowHttpAuth);
            if (list)
            {
                var all = await client.ListMeasurementsAsync(db, source.Token).ConfigureAwait(false);
                names = all.Take(200).ToArray();
                status = $"测点列表：{names.Count} 项（最多 200 项，可手工输入其他测点名）";
            }
            else
            {
                page = await client.ReadMeasurementPreviewAsync(db, measurement, 200, source.Token).ConfigureAwait(false);
                status = $"读取完成：{page.RowCount} 行 / {page.Columns.Count} 列" +
                    (page.Columns.Count == 0 ? "（服务器未返回列结构）" : "");
            }
        }
        catch (OperationCanceledException) { status = "查询已取消。"; }
        catch (InfluxClientException ex)
        {
            status = ex.Failure switch
            {
                InfluxFailure.HttpStatus when (int?)ex.StatusCode is 401 or 403 => "认证失败或无查询权限。",
                InfluxFailure.Timeout => "查询超时。",
                InfluxFailure.Network => "网络或 TLS 验证失败。",
                InfluxFailure.ResponseTooLarge => "预览响应超出有界容量，请缩小查询范围。",
                InfluxFailure.ServerError => "服务器拒绝查询，请检查数据库、测点和权限。",
                _ => "查询失败或响应格式不受支持。"
            };
        }
        catch (ArgumentException) { status = "请检查连接、数据库和测点名称。HTTP 认证需显式允许。"; }
        catch (InvalidOperationException) { status = "指定数据库不在当前连接的作用域内。"; }
        catch { status = "查询失败。"; }
        finally { source.Dispose(); }
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation) return;
                _request = null;
                _busy.Value = false;
                _status.Value = status;
                if (names is not null) _measurements.Value = names;
                if (page is not null) _result.Value = page;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task CopyCellAsync()
    {
        var page = _result.Value;
        var selected = _cell.Value;
        var clipboard = Root?.Platform.Clipboard;
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (page is null || selected is not { } cell || clipboard?.IsSupported != true || dispatcher is null)
        {
            _status.Value = "请选择单元格；当前平台须支持剪贴板。";
            return;
        }
        var value = page.GetValue(cell.Row, cell.Col);
        // Missing has no value to copy, null is explicit NULL, and empty string stays empty.
        if (value.Kind == ResultValueKind.Missing) { _status.Value = "缺失字段没有原始值。"; return; }
        string raw = value.Kind == ResultValueKind.Null ? "NULL" : value.Value ?? "";
        long generation = _generation;
        bool success = false;
        try { success = await clipboard.SetTextAsync(raw).ConfigureAwait(false); }
        catch { }
        try { dispatcher.Post(() => { if (generation == _generation) _status.Value = success ? "已复制原始值。" : "复制失败。"; }); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private Node BuildQueryPanel()
    {
        bool busy = _busy.Value;
        var names = _measurements.Value.Select(x => (Node)ActionButton("measurement-" + x, new ResultValue(ResultValueKind.String, x).DisplayText(80),
            () => SetMeasurement(x), !busy, x == _measurement.Value)).ToList();
        if (names.Count == 0) names.Add(new Text("加载测点或手动填写名称。") { Class = "note" });
        var grid = new List<Node>();
        var page = _result.Value;
        if (page is not null)
        {
            int rs = _rowOffset.Value, cs = _columnOffset.Value;
            int re = Math.Min(rs + RowWindow, page.RowCount), ce = Math.Min(cs + ColumnWindow, page.Columns.Count);
            var header = new List<Node> { new Text("#") { Class = "grid-index" } };
            for (int c = cs; c < ce; c++)
                header.Add(new Div { Class = "grid-header", Children = [new Text(new ResultValue(ResultValueKind.String, page.Columns[c]).DisplayText(70))] });
            if (page.Columns.Count > 0) grid.Add(new Div { Class = "grid-line", Children = [.. header] });
            for (int r = rs; r < re; r++)
            {
                var row = new List<Node> { new Text((r + 1).ToString()) { Class = "grid-index" } };
                for (int c = cs; c < ce; c++)
                {
                    int rr = r, cc = c;
                    var cell = ActionButton($"result-{rr}-{cc}", page.GetValue(rr, cc).DisplayText(70),
                        () => _cell.Value = (rr, cc), true, _cell.Value == (rr, cc));
                    cell.Class = "grid-cell";
                    row.Add(cell);
                }
                grid.Add(new Div { Class = "grid-line", Children = [.. row] });
            }
            if (page.RowCount == 0) grid.Add(new Text("无数据") { Class = "note" });
        }
        else grid.Add(new Text("执行预览后显示结果；默认只读。") { Class = "note" });

        var details = page is not null && _cell.Value is { } selected
            ? $"第 {selected.Row + 1} 行 · {page.Columns[selected.Col]}：{page.GetValue(selected.Row, selected.Col).DisplayText(500)}"
            : "选择单元格后可复制原始值。";
        return new Div { Class = "panel", Children = [
            new Text("查询预览（只读）") { Class = "section" },
            new Text("当前连接：" + _draft.Value.Name) { Class = "note" },
            ActionButton("back", "返回连接管理", BackToConnection),
            Field("数据库", "query-db", _queryDatabase.Value, SetQueryDatabase, !busy && string.IsNullOrWhiteSpace(_draft.Value.Database)),
            new Div { Class = "row", Children = [ActionButton("load-measurements", "加载测点", () => StartQuery(true), !busy)] },
            new Div { Class = "database-list", Children = [..names] },
            Field("测点名称", "query-measurement", _measurement.Value, SetMeasurement, !busy),
            new Div { Class = "row", Children = [
                ActionButton("preview-query", "读取最新 200 行", () => StartQuery(false), !busy, true),
                ActionButton("cancel-query", "取消", () => { ClearTest(); _status.Value = "已取消。"; }, busy),
                ActionButton("copy-cell", "复制原始值", () => _ = CopyCellAsync(), _cell.Value is not null)
            ] },
            new Div { Class = "status", Children = [new Text(_status.Value)] },
            new Div { Class = "row", Children = [
                ActionButton("prev-rows", "上一组行", () => _rowOffset.Value -= RowWindow, _rowOffset.Value > 0),
                ActionButton("next-rows", "下一组行", () => _rowOffset.Value += RowWindow, page is not null && _rowOffset.Value + RowWindow < page.RowCount),
                ActionButton("prev-cols", "上一组列", () => _columnOffset.Value -= ColumnWindow, _columnOffset.Value > 0),
                ActionButton("next-cols", "下一组列", () => _columnOffset.Value += ColumnWindow, page is not null && _columnOffset.Value + ColumnWindow < page.Columns.Count),
                new Text(page is null || page.RowCount == 0 ? "0 行" : $"行 {_rowOffset.Value + 1}–{Math.Min(_rowOffset.Value + RowWindow, page.RowCount)} / {page.RowCount}")
            ] },
            new Div { Class = "grid-window", Children = [..grid] },
            new Text(details) { Class = "note" }
        ] };
    }

    protected override string? GlobalStyleSheet => """
        .page { width: 100%; height: 100%; display: flex; flex-direction: column; background-color: var(--aw-bg); color: var(--aw-text); padding: 20px; gap: 14px; }
        .header { display: flex; flex-direction: column; gap: 4px; }
        .title { font-size: 25px; font-weight: 600; }
        .note { color: var(--aw-text-muted); font-size: 13px; }
        .workspace { flex: 1; min-height: 0; display: flex; gap: 14px; }
        .side { width: 285px; min-width: 210px; padding: 14px; display: flex; flex-direction: column; gap: 10px; background-color: var(--aw-surface); border: 1px solid var(--aw-border); border-radius: 8px; }
        .scroll { flex: 1; min-height: 0; overflow-y: auto; display: flex; flex-direction: column; gap: 6px; }
        .panel { flex: 1; min-width: 0; padding: 18px; display: flex; flex-direction: column; gap: 10px; border: 1px solid var(--aw-border); border-radius: 8px; background-color: var(--aw-surface); overflow-y: auto; }
        .section { font-size: 17px; font-weight: 600; }
        .row { display: flex; gap: 8px; flex-wrap: wrap; align-items: center; }
        .field { display: flex; flex-direction: column; gap: 4px; }
        .input { width: 100%; }
        .status { padding: 10px; border: 1px solid var(--aw-border); border-radius: 6px; }
        .entry { flex-shrink: 0; width: 100%; }
        .grid-window { min-height: 100px; max-height: 360px; overflow-x: auto; overflow-y: auto; border: 1px solid var(--aw-border); }
        .grid-line { display: flex; flex-direction: row; align-items: center; gap: 2px; }
        .grid-index { width: 44px; flex-shrink: 0; font-size: 12px; padding: 4px; }
        .grid-header { width: 130px; flex-shrink: 0; font-weight: 600; padding: 4px; border-bottom: 1px solid var(--aw-border); }
        .grid-cell { width: 130px; flex-shrink: 0; height: 28px; overflow: hidden; }
        .database-list { min-height: 80px; max-height: 180px; overflow-y: auto; display: flex; flex-direction: column; gap: 4px; padding: 8px; border: 1px solid var(--aw-border); border-radius: 6px; }
        """;

    private static ButtonCtl ActionButton(string id, string label, Action action, bool enabled = true, bool accent = false) =>
        new() { Id = id, IsEnabled = enabled, IsAccent = accent, OnClick = _ => action(), Children = [new Text(label)] };

    private static Div Field(string label, string id, string value, Action<string> changed, bool enabled, bool password = false) =>
        new() { Class = "field", Children = [
            new Text(label),
            new TextBoxCtl { Id = id, Class = "input", AriaLabel = label, Text = value, TextChanged = changed,
                IsEnabled = enabled, IsPassword = password }
        ] };

    protected override Node Build()
    {
        var d = _draft.Value;
        bool busy = _busy.Value;
        bool selected = _selected.Value is not null;
        var items = _items.Value;
        var buttons = new List<Node>();
        foreach (var entry in items)
        {
            var button = ActionButton("profile-" + entry.Id.ToString("N"), entry.Profile.Name,
                () => Select(entry), accent: _selected.Value == entry.Id);
            button.Class = "entry";
            buttons.Add(button);
        }
        if (buttons.Count == 0) buttons.Add(new Text("暂无保存的连接") { Class = "note" });
        var databases = _databases.Value.Select(x => (Node)new Text(x)).ToList();
        if (databases.Count == 0) databases.Add(new Text("测试通过后在此显示数据库。") { Class = "note" });
        return new Div { Class = "page", Children = [
            new Div { Class = "header", Children = [
                new Text("InfluxdbManager") { Class = "title" },
                new Text("连接管理 · InfluxDB 1.x / MiniInflux") { Class = "note" }
            ] },
            new Div { Class = "workspace", Children = [
                new Div { Class = "side", Children = [
                    new Text("我的连接") { Class = "section" },
                    new Div { Class = "row", Children = [
                        ActionButton("new", "新建", New, accent: true),
                        ActionButton("copy", "复制", Copy, selected && !busy)
                    ] },
                    new Div { Class = "scroll", Children = [.. buttons] },
                    new Div { Class = "row", Children = [
                        ActionButton("up", "上移", () => Move(-1), selected && !busy && _canSave.Value),
                        ActionButton("down", "下移", () => Move(1), selected && !busy && _canSave.Value),
                        ActionButton("delete", _confirmDelete.Value ? "确认删除" : "删除", Remove, selected && !busy && _canSave.Value)
                    ] }
                ] },
                _queryMode.Value ? BuildQueryPanel() : new Div { Class = "panel", Children = [
                    new Text(selected ? "编辑连接" : "新建连接") { Class = "section" },
                    Field("连接名称", "name", d.Name, v => Change(x => x with { Name = v }), !busy),
                    Field("服务地址（含端口或反向代理路径）", "address", d.Address, v => Change(x => x with { Address = v, Password = "", AllowHttpAuth = false }), !busy),
                    Field("指定数据库（可留空）", "database", d.Database, v => Change(x => x with { Database = v }), !busy),
                    Field("用户名（可留空）", "user", d.User, v => Change(x => x with { User = v, Password = "", AllowHttpAuth = false }), !busy),
                    Field("密码（仅当前连接编辑会话，不保存）", "password", d.Password, v => Change(x => x with { Password = v }), !busy, true),
                    new CheckBoxCtl { Id = "allow-http-auth", IsChecked = d.AllowHttpAuth, IsEnabled = !busy,
                        IsCheckedChanged = v => Change(x => x with { AllowHttpAuth = v == true }),
                        Children = [new Text("明确允许通过 HTTP 发送认证信息（不推荐，仅当前编辑会话）")] },
                    new Div { Class = "row", Children = [
                        ActionButton("save", "保存连接", Save, !busy && _canSave.Value, true),
                        ActionButton("test", "测试连接", StartTest, !busy),
                        ActionButton("open-query", "查询预览", OpenQuery, !busy),
                        ActionButton("cancel", "取消测试", () => { ClearTest(); _status.Value = "已取消。"; }, busy)
                    ] },
                    new Div { Class = "status", Children = [new Text(_status.Value)] },
                    new Text("数据库预览") { Class = "section" },
                    new Div { Class = "database-list", Children = [.. databases] }
                ] }
            ] },
            new Text("Native AOT · 只读连接验证 · 不修改服务器数据") { Class = "note" }
        ] };
    }
}
