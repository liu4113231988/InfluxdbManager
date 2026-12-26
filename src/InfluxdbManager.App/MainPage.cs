using AwAUI.UI;
using AwAUI.Threading;
using AwAUI.Platform;
using InfluxdbManager.Core;
using ButtonCtl = AwAUI.Controls.Button;
using TextBoxCtl = AwAUI.Controls.TextBox;
using CheckBoxCtl = AwAUI.Controls.CheckBox;

namespace InfluxdbManager.App;

internal sealed partial class MainPage : Component
{
    private sealed record Draft(string Name = "", string Address = "http://localhost:8086",
        string Database = "", string User = "", string Password = "", bool AllowHttpAuth = false, bool UseToken = false, bool MiniInflux = false)
    {
        public ConnectionProfile Profile() => new(Name.Trim(), Address.Trim(),
            string.IsNullOrWhiteSpace(Database) ? null : Database, UseToken || string.IsNullOrEmpty(User) ? null : User, UseToken, MiniInflux);
    }

    private readonly ConnectionStore _store;

    private readonly Func<QueryResultSpool> _spoolFactory;
    private readonly Func<QueryExportFormat, CancellationToken, Task<string?>>? _exportPicker;
    internal MainPage(ConnectionStore? store = null, Func<QueryResultSpool>? spoolFactory = null,
        Func<QueryExportFormat, CancellationToken, Task<string?>>? exportPicker = null,
        Func<LocalFileKind,CancellationToken,Task<string?>>? localPicker = null)
    {
        _store = store ?? ConnectionStore.ForCurrentUser();
        _spoolFactory = spoolFactory ?? QueryResultSpool.Create;
        _exportPicker = exportPicker;
        _localPicker = localPicker;
        _settingsStore=new SettingsStore(Path.Combine(_store.ConfigurationDirectory,"settings.json"));
    }
    private readonly State<IReadOnlyList<SavedConnection>> _items = new(Array.Empty<SavedConnection>());
    private readonly State<Draft> _draft = new(new Draft());
    private readonly State<Guid?> _selected = new((Guid?)null);
    private readonly State<bool> _canSave = new(false);
    private readonly State<bool> _busy = new(false);
    private readonly State<bool> _confirmDelete = new(false);
    private readonly State<string> _status = new("请选择或新建一个连接。");
    private readonly State<IReadOnlyList<string>> _databases = new(Array.Empty<string>());
    private sealed record WorkspaceSnapshot(string Database, string Measurement, string Tag, string Filter, int MeasurementOffset,
        IReadOnlyList<string> Databases, IReadOnlyList<string> Measurements,
        QueryResultPage? Retention, QueryResultPage? Fields, QueryResultPage? Tags, QueryResultPage? Values, QueryResultPage? Series,
        QueryResultPage? Result, int RowOffset, int ColumnOffset, (int Row, int Col)? Cell, string Status,
        string Sql = "", IReadOnlyList<QueryStreamChunk>? StreamPages = null, int StreamIndex = 0,
        QueryStreamChunk? DiskChunk = null, int DiskIndex = 0);

    private sealed class WorkspaceSession(Guid? savedId, ConnectionProfile profile, InfluxHttpClient client) : IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Guid? SavedId { get; } = savedId;
        public ConnectionProfile Profile { get; } = profile;
        public InfluxHttpClient Client { get; } = client;
        public WorkspaceSnapshot? Snapshot { get; set; }
        public QueryResultSpool? Cache { get; private set; }
        public EditorSession Editor { get; }=new();
        public HashSet<ResultRowRef> SelectedRows {get;}=new();
        public ResultTimeMode? TimeMode {get;set;}
        public QueryResultPage? SortPage {get;set;}
        public int SortColumn {get;set;}=-1;
        public bool SortDescending {get;set;}
        public int[]? SortOrder {get;set;}
        public void ReplaceCache(QueryResultSpool? next)
        {
            if (ReferenceEquals(Cache, next)) return;
            var previous = Cache; Cache = next; previous?.Dispose();
        }
        public void Dispose() { Snapshot = null; ReplaceCache(null); Client.Dispose(); }
    }

    private enum QueryAction { Databases, Measurements, Retention, Fields, Tags, Values, Series, Preview }

    private readonly State<IReadOnlyList<WorkspaceSession>> _sessions = new(Array.Empty<WorkspaceSession>());
    private readonly State<WorkspaceSession?> _active = new((WorkspaceSession?)null);
    private readonly State<QueryResultPage?> _retention = new((QueryResultPage?)null);
    private readonly State<QueryResultPage?> _fields = new((QueryResultPage?)null);
    private readonly State<QueryResultPage?> _tags = new((QueryResultPage?)null);
    private readonly State<QueryResultPage?> _tagValues = new((QueryResultPage?)null);
    private readonly State<QueryResultPage?> _series = new((QueryResultPage?)null);
    private readonly State<string> _treeFilter = new("");
    private readonly State<int> _measurementOffset = new(0);
    private readonly State<string> _tagKey = new("");
    private readonly State<bool> _queryMode = new(false);
    private readonly State<string> _queryDatabase = new("");
    private readonly State<string> _measurement = new("");
    private readonly State<IReadOnlyList<string>> _measurements = new(Array.Empty<string>());
    private readonly State<QueryResultPage?> _result = new((QueryResultPage?)null);
    private readonly State<string> _sql = new("");
    private readonly State<IReadOnlyList<QueryStreamChunk>> _streamPages = new(Array.Empty<QueryStreamChunk>());
    private readonly State<int> _streamIndex = new(0);
    private readonly State<QueryStreamChunk?> _diskChunk = new((QueryStreamChunk?)null);
    private readonly State<int> _diskIndex = new(0);
    private readonly State<string> _diskJump = new("1");
    private readonly State<bool> _fileOperation = new(false);
    private TimeSpan FullQueryTimeout => TimeSpan.FromMinutes(_settings.Value.FullQueryMinutes);
    private const int StreamPageLimit = 16, StreamCellLimit = 64_000, StreamTextLimit = 2 * 1024 * 1024;
    private readonly State<int> _rowOffset = new(0);
    private readonly State<int> _columnOffset = new(0);
    private readonly State<(int Row, int Col)?> _cell = new(((int Row, int Col)?)null);
    private int RowWindow => _settings.Value.ResultRows;
    private const int ColumnWindow = 6;
    private string _revision = "";
    private CancellationTokenSource? _request;
    private long _generation;

    protected override void OnMount()
    {
        LoadSettings();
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

    protected override void OnUnmount()
    {
        DisposeWritePlan();
        InvalidateRequest();
        foreach (var session in _sessions.Value) session.Dispose();
    }

    private void InvalidateRequest()
    {
        _pendingManagement.Value = null;
        _confirmManagementText.Value = "";
        ClearServerConfirmation();
        _generation++;
        var pending = _request;
        _request = null;
        try { pending?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ClearTest()
    {
        ResetConfiguration();
        ResetManagement();
        InvalidateRequest();
        _busy.Value = false;
        _fileOperation.Value = false;
        _databases.Value = Array.Empty<string>();
        _confirmDelete.Value = false;
        _measurements.Value = Array.Empty<string>();
        _measurementOffset.Value = 0;
        _treeFilter.Value = "";
        _retention.Value = null;
        ResetMeasurementObjects();
        ResetResult();
    }

    private void ResetMeasurementObjects()
    {
        _fields.Value = null;
        _tags.Value = null;
        _tagValues.Value = null;
        _series.Value = null;
        _tagKey.Value = "";
    }

    private void ResetResult(bool dropCache = false)
    {
        if (dropCache) { _active.Value?.ReplaceCache(null); _active.Value?.SelectedRows.Clear(); if(_active.Value is{} reset){reset.SortPage=null;reset.SortOrder=null;} _editorRevision.Value++; }
        _diskChunk.Value = null;
        _diskIndex.Value = 0;
        _diskJump.Value = "1";
        _result.Value = null;
        _streamPages.Value = Array.Empty<QueryStreamChunk>();
        _streamIndex.Value = 0;
        _rowOffset.Value = _columnOffset.Value = 0;
        _cell.Value = null;
    }

    private void New()
    {
        if (_mutating.Value) return;
        LeaveWorkspace();
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = null;
        _draft.Value = new Draft();
        _status.Value = "填写连接信息后保存或测试。";
    }

    private void Select(SavedConnection entry)
    {
        if (_mutating.Value) return;
        LeaveWorkspace();
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = entry.Id;
        var p = entry.Profile;
        _draft.Value = new Draft(p.Name, p.Address, p.Database ?? "", p.UserName ?? "", UseToken: p.UseToken, MiniInflux: p.MiniInflux);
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
        if (_selected.Value is null || _queryMode.Value) return;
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
        if (_busy.Value || !_canSave.Value || _queryMode.Value) return;
        ClearTest();
        var id = _selected.Value ?? Guid.NewGuid();
        var profile = _draft.Value.Profile();
        var next = _items.Value.ToList();
        var at = next.FindIndex(x => x.Id == id);
        if (at < 0) next.Add(new(id, profile)); else next[at] = new(id, profile);
        if (!Persist(next)) return;
        CloseSavedSessions(id, profile);
        _selected.Value = id;
        _draft.Value = _draft.Value with { Name = profile.Name, Address = profile.Address };
        _status.Value = "连接已保存（密码未保存）。";
    }

    private void Remove()
    {
        if (_selected.Value is not Guid id || !_canSave.Value || _busy.Value || _queryMode.Value) return;
        if (!_confirmDelete.Value)
        {
            _confirmDelete.Value = true;
            _status.Value = "再次点击确认删除，仅删除本地连接配置，不会删除数据库。";
            return;
        }
        ClearTest();
        if (!Persist(_items.Value.Where(x => x.Id != id))) return;
        CloseSavedSessions(id, null);
        New();
        _status.Value = "本地连接配置已删除，关联查询会话已关闭。";
    }

    private void Move(int direction)
    {
        if (_selected.Value is not Guid id || !_canSave.Value || _busy.Value || _queryMode.Value) return;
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
            using var client = new InfluxHttpClient(draft.Profile(), draft.Password, draft.AllowHttpAuth, TimeSpan.FromSeconds(_settings.Value.MetadataTimeoutSeconds));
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

    private void SaveWorkspace()
    {
        if (_active.Value is not { } session) return;
        session.Snapshot = new(_queryDatabase.Value, _measurement.Value, _tagKey.Value, _treeFilter.Value, _measurementOffset.Value, _databases.Value, _measurements.Value,
            _retention.Value, _fields.Value, _tags.Value, _tagValues.Value, _series.Value, _result.Value,
            _rowOffset.Value, _columnOffset.Value, _cell.Value,
            _busy.Value ? "旧请求已取消，保留已收到的结果，可重新加载。" : _status.Value,
            _sql.Value, _streamPages.Value, _streamIndex.Value, _diskChunk.Value, _diskIndex.Value);
    }

    private void LeaveWorkspace()
    {
        if (!_queryMode.Value) return;
        SaveWorkspace();
        ClearTest();
        _active.Value = null;
        CloseEditorTransient();
        _queryMode.Value = false;
    }

    private void OpenQuery()
    {
        if (_busy.Value || _queryMode.Value) return;
        if (_sessions.Value.Count >= 8) { _status.Value = "最多同时打开 8 个查询会话，请先关闭一个。"; return; }
        var draft = _draft.Value;
        try
        {
            var profile = draft.Profile();
            var client = new InfluxHttpClient(profile, draft.Password, draft.AllowHttpAuth, TimeSpan.FromSeconds(_settings.Value.MetadataTimeoutSeconds));
            var session = new WorkspaceSession(_selected.Value, profile, client);
            session.Snapshot = new(profile.Database ?? "", "", "", "", 0,
                profile.Database is not null ? [profile.Database] : _databases.Value,
                [], null, null, null, null, null, null, 0, 0, null,
                "请选择数据库与测点。当前仅支持只读预览，最多 200 行。");
            _sessions.Value = [.._sessions.Value, session];
            _draft.Value = draft with { Password = "", AllowHttpAuth = false };
            ActivateSession(session);
        }
        catch (ArgumentException) { _status.Value = "连接信息无效；HTTP 认证需显式允许。"; }
        catch { _status.Value = "无法打开查询会话。"; }
    }

    private void ActivateSession(WorkspaceSession session)
    {
        if (_mutating.Value) return;
        if (!_sessions.Value.Contains(session) || ReferenceEquals(_active.Value, session)) return;
        LeaveWorkspace();
        ClearTest();
        _active.Value = session;
        _queryMode.Value = true;
        var state = session.Snapshot!;
        _queryDatabase.Value = state.Database; _measurement.Value = state.Measurement; _tagKey.Value = state.Tag;
        _treeFilter.Value = state.Filter; _measurementOffset.Value = state.MeasurementOffset;
        _databases.Value = state.Databases; _measurements.Value = state.Measurements;
        _retention.Value = state.Retention; _fields.Value = state.Fields; _tags.Value = state.Tags; _tagValues.Value = state.Values; _series.Value = state.Series;
        _result.Value = state.Result; _rowOffset.Value = state.RowOffset; _columnOffset.Value = state.ColumnOffset; _cell.Value = state.Cell;
        CloseEditorTransient();
        _sql.Value = state.Sql; _streamPages.Value = state.StreamPages ?? []; _streamIndex.Value = state.StreamIndex;
        _diskChunk.Value = state.DiskChunk; _diskIndex.Value = state.DiskIndex; _diskJump.Value = (state.DiskIndex + 1).ToString();
        _status.Value = state.Status;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        dispatcher?.Post(()=>{if(ReferenceEquals(_active.Value,session)&&EditorInput() is{} input)input.SetSelectionRange(Math.Clamp(session.Editor.Start,0,_sql.Value.Length),Math.Clamp(session.Editor.End,0,_sql.Value.Length));});
    }

    private void CloseSession(WorkspaceSession session)
    {
        if (_mutating.Value) return;
        if (!_sessions.Value.Contains(session)) return;
        if (ReferenceEquals(_active.Value, session)) LeaveWorkspace();
        _sessions.Value = _sessions.Value.Where(s => !ReferenceEquals(s, session)).ToArray();
        session.Dispose();
        if (!_queryMode.Value) _status.Value = "查询会话已关闭。";
    }

    private void CloseSavedSessions(Guid id, ConnectionProfile? replacement)
    {
        foreach (var session in _sessions.Value.Where(s => s.SavedId == id && s.Profile != replacement).ToArray())
            CloseSession(session);
    }

    private void BackToConnection()
    {
        if (_mutating.Value) return;
        LeaveWorkspace();
        _status.Value = "返回连接编辑；查询会话仍保持打开。";
    }

    private void SetQueryDatabase(string database)
    {
        if (_busy.Value || database == _queryDatabase.Value || _active.Value is not { } session) return;
        if (session.Profile.Database is { } scope && !string.Equals(scope, database, StringComparison.Ordinal)) return;
        InvalidateRequest();
        _measurements.Value = [];
        _measurementOffset.Value = 0;
        _retention.Value = null;
        ResetMeasurementObjects();
        ResetResult(dropCache: true);
        _queryDatabase.Value = database;
        CloseEditorTransient();
        _managementDraft.Value = new();
        ResetAdvanced();
        DisposeWritePlan();
        _measurement.Value = "";
        _status.Value = "数据库已切换，旧元数据与结果已清除。";
    }

    private void SetMeasurement(string measurement)
    {
        if (_busy.Value || measurement == _measurement.Value) return;
        InvalidateRequest();
        ResetResult(dropCache: true);
        ResetMeasurementObjects();
        _measurement.Value = measurement;
        CloseEditorTransient();
        ClearAdvancedResults();
        DisposeWritePlan();
        _pendingManagement.Value = null;
        _status.Value = "测点已切换，旧元数据与结果已清除。";
    }

    private void SetTag(string tag)
    {
        if (_busy.Value || tag == _tagKey.Value) return;
        _tagValues.Value = null;
        _tagKey.Value = tag;
        StartQuery(QueryAction.Values);
    }

    private void CancelQuery()
    {
        if (_mutating.Value) return;
        InvalidateRequest();
        _busy.Value = false;
        _status.Value = _fileOperation.Value ? "已请求取消；未完成缓存或导出不会替换原有结果。" :
            _streamPages.Value.Count > 0 ? "已取消；保留已收到的部分结果。" : "已取消。";
        _fileOperation.Value = false;
    }

    private void LoadMeasurementPage(int offset)
    {
        if (_busy.Value || offset < 0 || offset > 1_000_000) return;
        _measurementOffset.Value = offset;
        StartQuery(QueryAction.Measurements);
    }

    private void StartQuery(QueryAction action)
    {
        if (_busy.Value || _active.Value is not { } session) return;
        InvalidateRequest();
        // Refresh clears only data owned by the refreshed node, not unrelated session state.
        switch (action)
        {
            case QueryAction.Databases: _databases.Value = []; break;
            case QueryAction.Measurements: _measurements.Value = []; break;
            case QueryAction.Retention: _retention.Value = null; break;
            case QueryAction.Fields: _fields.Value = null; break;
            case QueryAction.Tags: _tags.Value = null; _tagValues.Value = null; _tagKey.Value = ""; break;
            case QueryAction.Values: _tagValues.Value = null; break;
            case QueryAction.Series: _series.Value = null; break;
            case QueryAction.Preview: ResetResult(dropCache: true); break;
        }
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { _status.Value = "UI 调度器不可用。"; return; }
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        _busy.Value = true;
        _status.Value = action == QueryAction.Preview ? "正在读取最新 200 行…" : "正在加载元数据…";
        _ = QueryAsync(session, _queryDatabase.Value, _measurement.Value, _tagKey.Value, _measurementOffset.Value, action, source, generation, dispatcher);
    }

    private async Task QueryAsync(WorkspaceSession session, string db, string measurement, string tag, int measurementOffset, QueryAction action,
        CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        string status;
        IReadOnlyList<string>? names = null;
        QueryResultPage? page = null;
        try
        {
            var client = session.Client;
            switch (action)
            {
                case QueryAction.Databases:
                    if (session.Profile.Database is { } scope)
                    {
                        await client.ProbeConfiguredDatabaseAsync(source.Token).ConfigureAwait(false);
                        names = [scope];
                    }
                    else
                        names = await client.ListDatabasesAsync(source.Token).ConfigureAwait(false);
                    status = $"数据库列表：{names.Count} 项（显示前 200 个匹配项，可筛选全部）";
                    break;
                case QueryAction.Measurements:
                    names = (await client.ListMeasurementsPageAsync(db, measurementOffset, source.Token).ConfigureAwait(false)).Take(200).ToArray();
                    status = $"测点列表：{names.Count} 项（偏移 {measurementOffset}，每页最多 200 项）";
                    break;
                case QueryAction.Retention:
                    page = await client.ListRetentionPoliciesAsync(db, source.Token).ConfigureAwait(false);
                    status = $"保留策略：{page.RowCount} 项";
                    break;
                case QueryAction.Fields:
                    page = await client.ListFieldKeysAsync(db, measurement, source.Token).ConfigureAwait(false);
                    status = $"字段：{page.RowCount} 项";
                    break;
                case QueryAction.Tags:
                    page = await client.ListTagKeysAsync(db, measurement, source.Token).ConfigureAwait(false);
                    status = $"标签键：{page.RowCount} 项";
                    break;
                case QueryAction.Series:
                    page = await client.ListSeriesAsync(db, measurement, source.Token).ConfigureAwait(false);
                    status = $"序列：{page.RowCount} 项（最多 200 项）";
                    break;
                case QueryAction.Values:
                    page = await client.ListTagValuesAsync(db, measurement, tag, source.Token).ConfigureAwait(false);
                    status = $"标签值：{page.RowCount} 项（最多 200 项）";
                    break;
                default:
                    page = await client.ReadMeasurementPreviewAsync(db, measurement, 200, source.Token).ConfigureAwait(false);
                    status = $"读取完成：{page.RowCount} 行 / {page.Columns.Count} 列" +
                        (page.Columns.Count == 0 ? "（服务器未返回列结构）" : "");
                    break;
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
                InfluxFailure.ResponseTooLarge => "响应超出有界容量，请缩小查询范围。",
                InfluxFailure.ServerError => "服务器拒绝查询，请检查数据库、测点和权限。",
                _ => "查询失败或响应格式不受支持。"
            };
        }
        catch (ArgumentException) { status = "请检查数据库、测点或标签名称。"; }
        catch (InvalidOperationException) { status = "指定数据库不在当前连接的作用域内。"; }
        catch { status = "查询失败。"; }
        finally { source.Dispose(); }
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, session)) return;
                _request = null;
                _busy.Value = false;
                _status.Value = status;
                switch (action)
                {
                    case QueryAction.Databases: if (names is not null) _databases.Value = names; break;
                    case QueryAction.Measurements: if (names is not null) _measurements.Value = names; break;
                    case QueryAction.Retention: _retention.Value = page; break;
                    case QueryAction.Fields: _fields.Value = page; break;
                    case QueryAction.Tags: _tags.Value = page; break;
                    case QueryAction.Values: _tagValues.Value = page; break;
                    case QueryAction.Series: _series.Value = page; break;
                    case QueryAction.Preview: _result.Value = page; break;
                }
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void SetSql(string sql)
    {
        if (_busy.Value || sql == _sql.Value) return;
        if(sql.Length>InfluxQlEditor.MaxDocumentChars){_status.Value="编辑文档最多 64 Ki 字符。";_editorRevision.Value++;return;}
        if(!_applyingEditor&&_active.Value is{} session)session.Editor.RecordUndo(_sql.Value);
        _sql.Value = sql;
        if(_suggestionsOpen.Value)UpdateEditorSuggestions(false);
        _editorRevision.Value++;
        ResetResult(dropCache: true);
        _status.Value = "查询文本已修改，旧结果已清除。";
    }

    private void GenerateSql()
    {
        if (string.IsNullOrWhiteSpace(_measurement.Value)) { _status.Value = "请先选择或输入测点。"; return; }
        var m = _measurement.Value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        SetSql("SELECT * FROM \"" + m + "\" ORDER BY time DESC LIMIT 200");
    }

    private void SelectStreamPage(int index)
    {
        var pages = _streamPages.Value;
        if (index < 0 || index >= pages.Count) return;
        _streamIndex.Value = index;
        _result.Value = pages[index].Page;
        _rowOffset.Value = _columnOffset.Value = 0;
        _cell.Value = null;
    }

    private void StartStreamQuery()=>StartStreamQuery(false);
    private void StartStreamQuery(bool current)
    {
        if (_busy.Value || _active.Value is not { } session) return;
        var statements=PrepareEditorStatements(session,current);if(statements is null)return;
        InvalidateRequest();
        ResetResult(dropCache: true);
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { _status.Value = "UI 调度器不可用。"; return; }
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        _busy.Value = true;
        _status.Value = "正在流式读取只读查询…";
        RecordEditorHistory(session,statements);
        _ = StreamQueryAsync(session, _queryDatabase.Value, statements, TimeSpan.FromSeconds(_settings.Value.MetadataTimeoutSeconds), source, generation, dispatcher);
    }

    private async Task StreamQueryAsync(WorkspaceSession session, string db, IReadOnlyList<EditorStatement> statements, TimeSpan timeout,
        CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        var chunks = new List<QueryStreamChunk>(StreamPageLimit);
        int rowCount = 0, cells = 0;
        long chars = 0;
        bool limited = false;
        string status;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await foreach (var chunk in EditorExecution.ExecuteAsync(session.Client,db,statements,session.Profile.Database is not null,timeout,source.Token).ConfigureAwait(false))
            {
                int nextCells = chunk.Page.RowCount * chunk.Page.Columns.Count;
                if (chunks.Count >= StreamPageLimit || cells + nextCells > StreamCellLimit ||
                    chars + chunk.TextLength > StreamTextLimit)
                {
                    limited = true;
                    break; // dispose streamed HTTP response; do not claim full result or server-side KILL
                }
                chunks.Add(chunk);
                rowCount += chunk.Page.RowCount;
                cells += nextCells;
                chars += chunk.TextLength;
                var received = chunks.ToArray(); // at most 16 retained pages; capped UI posts
                int receivedRows = rowCount;
                dispatcher.Post(() =>
                {
                    if (generation != _generation || !ReferenceEquals(_active.Value, session)) return;
                    bool wasEmpty = _streamPages.Value.Count == 0;
                    _streamPages.Value = received;
                    if (wasEmpty) SelectStreamPage(0);
                    _status.Value = $"正在读取：已收到 {received.Length} 批 / {receivedRows} 行";
                });
            }
            status = limited
                ? $"达到预览上限：保留 {chunks.Count} 批 / {rowCount} 行，未读取完整结果；请缩小查询范围。"
                : $"流式查询完成：{chunks.Count} 批 / {rowCount} 行 · {timer.ElapsedMilliseconds} ms。";
        }
        catch (OperationCanceledException) { status = "查询已取消；保留已收到的部分结果。"; }
        catch (InfluxClientException ex)
        {
            status = "查询中断：" + (ex.Failure switch
            {
                InfluxFailure.HttpStatus when (int?)ex.StatusCode is 401 or 403 => "认证失败或无查询权限。",
                InfluxFailure.HttpStatus => $"服务器 HTTP {(int?)ex.StatusCode}。",
                InfluxFailure.Timeout => "查询超时。",
                InfluxFailure.Network => "网络或 TLS 验证失败。",
                InfluxFailure.ServerError => "服务器拒绝查询。",
                InfluxFailure.ResponseTooLarge => "单批响应超过容量上限。",
                _ => "响应不完整或格式无效。"
            }) + $" 已保留 {chunks.Count} 批 / {rowCount} 行。";
        }
        catch (ArgumentException) { status = "查询或数据库参数无效。"; }
        catch (InvalidOperationException) { status = "查询连接已不可用或超出数据库作用域。"; }
        catch { status = "查询失败；保留已收到的部分结果。"; }
        finally { source.Dispose(); }

        try
        {
            var finalPages = chunks.ToArray();
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, session)) return;
                _request = null;
                _busy.Value = false;
                bool wasEmpty = _streamPages.Value.Count == 0;
                _streamPages.Value = finalPages;
                if (wasEmpty && finalPages.Length > 0) SelectStreamPage(0);
                _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void StartDiskQuery()=>StartDiskQuery(false);
    private void StartDiskQuery(bool current)
    {
        if (_busy.Value || _active.Value is not { } session) return;
        var statements=PrepareEditorStatements(session,current);if(statements is null)return;
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { _status.Value = "UI 调度器不可用。"; return; }
        InvalidateRequest();
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        var db = _queryDatabase.Value;var timeout=FullQueryTimeout;
        _busy.Value = true; _fileOperation.Value = true;
        _status.Value = "正在完整读取到临时磁盘，未完成前保留原结果…";
        RecordEditorHistory(session,statements);
        _ = Task.Run(() => DiskQueryAsync(session, db, statements, timeout, source, generation, dispatcher));
    }

    private async Task DiskQueryAsync(WorkspaceSession session, string db, IReadOnlyList<EditorStatement> statements, TimeSpan timeout,
        CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        QueryResultSpool? spool = null;
        string status;
        QueryStreamChunk? first = null;
        bool complete = false;
        try
        {
            spool = _spoolFactory();
            var progress = System.Diagnostics.Stopwatch.StartNew();
            await foreach (var chunk in EditorExecution.ExecuteAsync(session.Client,db,statements,session.Profile.Database is not null,timeout,source.Token).ConfigureAwait(false))
            {
                await spool.AppendAsync(chunk, source.Token).ConfigureAwait(false);
                if (spool.PageCount == 1 || progress.ElapsedMilliseconds >= 250)
                {
                    var display = $"缓存中：{spool.PageCount} 批 / {spool.RowCount} 行 / {spool.Bytes / 1048576.0:F1} MiB";
                    dispatcher.Post(() => { if (generation == _generation && ReferenceEquals(_active.Value, session)) _status.Value = display; });
                    progress.Restart();
                }
            }
            await spool.CompleteAsync(source.Token).ConfigureAwait(false);
            if (spool.PageCount > 0) first = await spool.ReadPageAsync(0, source.Token).ConfigureAwait(false);
            source.Token.ThrowIfCancellationRequested();
            complete = true;
            status = $"完整磁盘结果：{spool.PageCount} 批 / {spool.RowCount} 行 / {spool.Bytes / 1048576.0:F1} MiB";
        }
        catch (OperationCanceledException) { status = "已取消磁盘读取，保留原结果。"; }
        catch (InvalidDataException) { status = "达到磁盘缓存容量或格式限制，保留原结果；可直接流式导出。"; }
        catch (InfluxClientException ex) { status = "查询中断（" + ex.Failure + "），保留原结果。"; }
        catch { status = "磁盘读取失败，保留原结果。"; }

        QueryResultSpool? ready = complete ? spool : null;
        if (!complete) spool?.Dispose();
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, session)) { ready?.Dispose(); return; }
                _request = null; _busy.Value = false; _fileOperation.Value = false;
                if (ready is not null)
                {
                    ResetResult(dropCache: true);
                    session.ReplaceCache(ready);
                    _diskChunk.Value = first;
                    _result.Value = first?.Page;
                }
                _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { ready?.Dispose(); }
        catch (InvalidOperationException) { ready?.Dispose(); }
        finally { source.Dispose(); }
    }

    private void StartDiskPage(int index)
    {
        if (_busy.Value || _active.Value is not { Cache: { } cache } session || index < 0 || index >= cache.PageCount) return;
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) return;
        InvalidateRequest();
        var source = new CancellationTokenSource(); _request = source; var generation = _generation;
        _busy.Value = true; _fileOperation.Value = true;
        _ = Task.Run(async () =>
        {
            QueryStreamChunk? page = null;
            string status;
            try { page = await cache.ReadPageAsync(index, source.Token).ConfigureAwait(false); status = $"磁盘页 {index + 1} / {cache.PageCount} · {cache.RowCount} 行总计"; }
            catch (OperationCanceledException) { status = "已取消读页。"; }
            catch { status = "磁盘页读取失败；原页保持不变。"; }
            try
            {
                dispatcher.Post(() =>
                {
                    if (generation != _generation || !ReferenceEquals(_active.Value, session) || !ReferenceEquals(session.Cache, cache)) return;
                    _request = null; _busy.Value = false; _fileOperation.Value = false;
                    if (page is not null)
                    {
                        _diskIndex.Value = index; _diskJump.Value = (index + 1).ToString(); _diskChunk.Value = page;
                        _result.Value = page.Page; _rowOffset.Value = _columnOffset.Value = 0; _cell.Value = null;
                    }
                    _status.Value = status;
                });
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            finally { source.Dispose(); }
        });
    }

    private void StartExport(QueryExportFormat format)
    {
        if (_busy.Value || _active.Value is not { } session) return;
        var cache = session.Cache;
        IReadOnlyList<EditorStatement>? statements=null;
        if(cache is null){statements=PrepareEditorStatements(session,false);if(statements is null)return;}
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        var provider = Root?.Platform.Files;
        if (dispatcher is null || _exportPicker is null && provider?.IsSupported != true)
        { _status.Value = "当前平台不支持本地保存位置选择。"; return; }
        InvalidateRequest();
        var source = new CancellationTokenSource(); _request = source; var generation = _generation;
        _busy.Value = true; _fileOperation.Value = true;
        _status.Value = "请选择导出文件的保存位置…";
        _ = ExportUiAsync(session, cache, _queryDatabase.Value, statements, FullQueryTimeout, format, provider, source, generation, dispatcher);
    }

    private async Task ExportUiAsync(WorkspaceSession session, QueryResultSpool? cache, string db, IReadOnlyList<EditorStatement>? statements, TimeSpan timeout,
        QueryExportFormat format, StorageProvider? provider, CancellationTokenSource source, long generation, IDispatcher dispatcher, SelectionSource? selection=null)
    {
        string status;
        try
        {
            string? path;
            if (_exportPicker is not null) path = await _exportPicker(format, source.Token).ConfigureAwait(false);
            else
            {
                string ext = format == QueryExportFormat.Json ? "json" : "csv";
                var options = new FilePickerOptions
                {
                    Title = selection is not null ? "导出所选行" : cache is null ? "重新查询并完整导出" : "导出完整磁盘缓存",
                    DefaultExtension = ext, SuggestedFileName = (selection is null?"InfluxdbManager-":"InfluxdbManager-selected-") + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "." + ext
                };
                var type = new FilePickerFileType(ext.ToUpperInvariant());
                type.Patterns.Add("*." + ext);
                options.FileTypes.Add(type);
                // Windows picker supplies its overwrite prompt; the exporter checks the original file stamp before commit.
                var file = await provider!.SaveFileAsync(options).WaitAsync(source.Token).ConfigureAwait(false);
                path = file?.Path;
            }
            source.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path)) status = "已取消导出。";
            else
            {
                if (!Path.IsPathFullyQualified(path)) throw new IOException("Not a local absolute file path.");
                path = Path.GetFullPath(path);
                var appRoot = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfluxdbManager"));
                if (path.StartsWith(appRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new IOException("Application configuration/cache is not an export destination.");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result = await Task.Run(() => QueryExport.WriteAsync(selection is not null ? selection.ReadAsync(false,source.Token) : cache is not null ? cache.ReadAllAsync(source.Token) :
                    EditorExecution.ExecuteAsync(session.Client,db,statements!,session.Profile.Database is not null,timeout,source.Token), path, format,
                    overwrite: File.Exists(path), progress: stats =>
                    {
                        if (stats.Pages != 1 && clock.ElapsedMilliseconds < 250) return;
                        clock.Restart();
                        dispatcher.Post(() =>
                        {
                            if (generation == _generation && ReferenceEquals(_active.Value, session))
                                _status.Value = $"导出中：{stats.Pages} 批 / {stats.Rows} 行";
                        });
                    }, token: source.Token), source.Token).ConfigureAwait(false);
                status = $"{(selection is not null?"所选行":"")}导出完成：{result.Pages} 批 / {result.Rows} 行（{Path.GetFileName(path)}）";
            }
        }
        catch (OperationCanceledException) { status = "已取消导出，原文件未被未完成结果替换。"; }
        catch (InvalidDataException) { status = "导出失败；列结构不一致请使用长表 CSV 或 JSON，原文件保留。"; }
        catch (InfluxClientException ex) { status = "查询导出中断（" + ex.Failure + "），原文件保留。"; }
        catch { status = "导出失败（容量、路径、文件权限、列结构或连接异常）；未完成文件不替换原文件。"; }
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, session)) return;
                _request = null; _busy.Value = false; _fileOperation.Value = false; _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        finally { source.Dispose(); }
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
        var grid = new List<Node>();
        var page = _result.Value;
        if (page is not null)
        {
            int rs = _rowOffset.Value, cs = _columnOffset.Value;
            int re = Math.Min(rs + RowWindow, page.RowCount), ce = Math.Min(cs + ColumnWindow, page.Columns.Count);
            var header = new List<Node> { new Text("#") { Class = "grid-index" } };
            for(int c=cs;c<ce;c++)
            {
                int column=c;var headerButton=ActionButton("result-sort-"+c,new ResultValue(ResultValueKind.String,page.Columns[c]).DisplayText(70)+SortMarker(page,c),
                    ()=>SortResult(page,column),!busy);
                headerButton.Class="grid-header";headerButton.Style=ResultColumnStyle(page,c);header.Add(headerButton);
            }
            if (page.Columns.Count > 0) grid.Add(new Div { Class = "grid-line", Children = [.. header] });
            for (int position = rs; position < re; position++)
            {
                int r=DisplayRow(page,position);
                int rowIndex=r;bool marked=IsRowSelected(r);
                var mark=ActionButton("result-row-"+r,(marked?"✓ ":"")+(r+1),()=>ToggleResultRow(rowIndex),!busy,marked);mark.Class="grid-index";
                var row = new List<Node> { mark };
                for (int c = cs; c < ce; c++)
                {
                    int rr = r, cc = c;
                    var cell = ActionButton($"result-{rr}-{cc}", DisplayResultCell(page,rr,cc),
                        () => _cell.Value = (rr, cc), true, _cell.Value == (rr, cc));
                    cell.Class = "grid-cell";cell.Style=ResultColumnStyle(page,c);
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
            new Text("InfluxQL 查询（只读）") { Class = "section" },
            ActionButton("manage-objects", "数据库与对象管理", OpenManagement, !busy),
            new Text("当前会话：" + _active.Value?.Profile.Name) { Class = "note" },
            new Div { Class = "row", Children = [ActionButton("back", "返回连接管理", BackToConnection), ActionButton("close-session", "关闭当前会话", () => { if (_active.Value is { } session) CloseSession(session); })] },
            Field("数据库", "query-db", _queryDatabase.Value, SetQueryDatabase, !busy && _active.Value?.Profile.Database is null),
            new Div { Class = "row", Children = [ActionButton("load-measurements", "加载测点", () => LoadMeasurementPage(0), !busy)] },
            Field("测点名称", "query-measurement", _measurement.Value, SetMeasurement, !busy),
            new Div { Class = "row", Children = [
                ActionButton("preview-query", "读取最新 200 行", () => StartQuery(QueryAction.Preview), !busy, true),
                ActionButton("cancel-query", "取消", CancelQuery, busy),
                ActionButton("copy-cell", "复制原始值", () => _ = CopyCellAsync(), _cell.Value is not null)
            ] },
            BuildSqlEditor(busy),
            new Div { Class = "row", Children = [
                ActionButton("generate-sql", "生成 SELECT", GenerateSql, !busy),
                ActionButton("run-sql", "执行全部只读 SQL", StartStreamQuery, !busy, true),
                ActionButton("run-current","执行选中/当前",()=>StartStreamQuery(true),!busy),
                ActionButton("run-disk", "完整读取到临时磁盘", StartDiskQuery, !busy),
                ActionButton("run-current-disk","选中/当前完整读取",()=>StartDiskQuery(true),!busy),
                ActionButton("cancel-sql", "取消", CancelQuery, busy)
            ] },
            new Div { Class = "row", Children = [
                new Text(_active.Value?.Cache is null ? "完整导出将重新执行整个文档" : "导出当前完整磁盘缓存"),
                ActionButton("export-json", "JSON", () => StartExport(QueryExportFormat.Json), !busy),
                ActionButton("export-csv", "CSV 长表", () => StartExport(QueryExportFormat.Csv), !busy),
                ActionButton("export-wide", "CSV 宽表", () => StartExport(QueryExportFormat.CsvWide), !busy)
            ] },
            new Div { Class = "status", Children = [new Text(_status.Value)] },
            BuildStreamPageSelector(),
            BuildResultTools(page,busy),
            new Div { Class = "row", Children = [
                ActionButton("prev-rows", "上一组行", () => _rowOffset.Value = Math.Max(0,_rowOffset.Value - RowWindow), _rowOffset.Value > 0),
                ActionButton("next-rows", "下一组行", () => _rowOffset.Value += RowWindow, page is not null && _rowOffset.Value + RowWindow < page.RowCount),
                ActionButton("prev-cols", "上一组列", () => _columnOffset.Value -= ColumnWindow, _columnOffset.Value > 0),
                ActionButton("next-cols", "下一组列", () => _columnOffset.Value += ColumnWindow, page is not null && _columnOffset.Value + ColumnWindow < page.Columns.Count),
                new Text(page is null || page.RowCount == 0 ? "0 行" : $"行 {_rowOffset.Value + 1}–{Math.Min(_rowOffset.Value + RowWindow, page.RowCount)} / {page.RowCount}")
            ] },
            new Div { Class = "grid-window", Children = [..grid] },
            new Text(details) { Class = "note" }
        ] };
    }

    private Node BuildStreamPageSelector()
    {
        if (_active.Value?.Cache is { } cache)
        {
            var current = _diskChunk.Value;
            return new Div { Class = "field", Children = [
                new Text($"完整磁盘结果 · {cache.PageCount} 批 / {cache.RowCount} 行 · {cache.Bytes / 1048576.0:F1} MiB"),
                new Text($"当前批 {_diskIndex.Value + 1} · 语句 {(current?.StatementId??0)+1} · {new ResultValue(ResultValueKind.String, current?.SeriesName ?? "空结果").DisplayText(55)} · " +
                    string.Join(", ", current?.Tags.Take(6).Select(t => new ResultValue(ResultValueKind.String, t.Key + "=" + t.Value).DisplayText(60)) ?? [])),
                new Div { Class = "row", Children = [
                    ActionButton("disk-prev", "上一批", () => StartDiskPage(_diskIndex.Value - 1), !_busy.Value && _diskIndex.Value > 0),
                    ActionButton("disk-next", "下一批", () => StartDiskPage(_diskIndex.Value + 1), !_busy.Value && _diskIndex.Value + 1 < cache.PageCount),
                    new TextBoxCtl { Id = "disk-jump", Text = _diskJump.Value, TextChanged = v => _diskJump.Value = v, IsEnabled = !_busy.Value, Style = "width:100px;" },
                    ActionButton("disk-go", "跳转批次", () => { if (int.TryParse(_diskJump.Value, out int number)) StartDiskPage(number - 1); }, !_busy.Value)
                ] }
            ] };
        }
        var pages = _streamPages.Value;
        if (pages.Count == 0) return new Div();
        var items = new List<Node>();
        for (int i = 0; i < pages.Count; i++)
        {
            int index = i;
            var chunk = pages[i];
            string tagText = string.Join(", ", chunk.Tags.Take(6).Select(t =>
                new ResultValue(ResultValueKind.String, t.Key).DisplayText(24) + "=" +
                new ResultValue(ResultValueKind.String, t.Value).DisplayText(36)));
            string label = $"批 {i + 1} · 语句 {chunk.StatementId+1} · " + new ResultValue(ResultValueKind.String, chunk.SeriesName ?? "空结果").DisplayText(55) +
                (tagText.Length > 0 ? $" [{tagText}]" : "") + $" · {chunk.Page.RowCount} 行";
            if (chunk.Partial) label += " · partial";
            items.Add(ActionButton("stream-page-" + i, label, () => SelectStreamPage(index), true, i == _streamIndex.Value));
        }
        return new Div { Class = "database-list", Children = [..items] };
    }

    private static IEnumerable<string> ColumnValues(QueryResultPage? page, string column)
    {
        if (page is null) yield break;
        int index = Array.IndexOf(page.Columns.ToArray(), column);
        if (index < 0) yield break;
        for (int row = 0; row < page.RowCount; row++)
            if (page.GetValue(row, index).Value is { } value)
                yield return value;
    }

    private Node BuildObjectTree()
    {
        bool busy = _busy.Value;
        var items = new List<Node>();
        items.Add(new Text("数据库对象") { Class = "section" });
        items.Add(ActionButton("load-databases", "刷新数据库", () => StartQuery(QueryAction.Databases), !busy));
        items.Add(Field("筛选当前列表", "tree-filter", _treeFilter.Value, v => _treeFilter.Value = v, !busy));
        bool Matches(string value) => string.IsNullOrEmpty(_treeFilter.Value) || value.Contains(_treeFilter.Value, StringComparison.OrdinalIgnoreCase);
        var matchedDatabases = _databases.Value.Where(Matches).Take(201).ToArray();
        if (matchedDatabases.Length > 200)
            items.Add(new Text("仅显示前 200 个匹配数据库，请输入筛选条件以定位其余数据库。") { Class = "note" });
        foreach (var db in matchedDatabases.Take(200))
            items.Add(ActionButton("db-" + db, "数据库 · " + new ResultValue(ResultValueKind.String, db).DisplayText(60),
                () => SetQueryDatabase(db), !busy, db == _queryDatabase.Value));
        if (!string.IsNullOrWhiteSpace(_queryDatabase.Value))
        {
            items.Add(new Text("已选库 · " + _queryDatabase.Value) { Class = "section" });
            items.Add(ActionButton("load-rps", "保留策略", () => StartQuery(QueryAction.Retention), !busy));
            foreach (var policy in ColumnValues(_retention.Value, "name"))
                items.Add(new Text("  RP · " + new ResultValue(ResultValueKind.String, policy).DisplayText(64)) { Class = "note" });
            items.Add(new Text("测点（数据库级列表；预览使用默认 RP）") { Class = "note" });
            items.Add(new Div { Class = "row", Children = [
                ActionButton("prev-measurements", "上一页", () => LoadMeasurementPage(_measurementOffset.Value - 200), !busy && _measurementOffset.Value > 0),
                ActionButton("next-measurements", "下一页", () => LoadMeasurementPage(_measurementOffset.Value + 200), !busy && _measurements.Value.Count == 200 && _measurementOffset.Value < 1_000_000)
            ] });
            foreach (var x in _measurements.Value.Where(Matches))
                items.Add(ActionButton("measurement-" + x, new ResultValue(ResultValueKind.String, x).DisplayText(80),
                    () => SetMeasurement(x), !busy, x == _measurement.Value));
            if (!string.IsNullOrWhiteSpace(_measurement.Value))
            {
                items.Add(new Text("已选测点 · " + _measurement.Value) { Class = "section" });
                items.Add(ActionButton("load-fields", "加载字段", () => StartQuery(QueryAction.Fields), !busy));
                if (_fields.Value is { } fieldPage)
                {
                    int keyIndex = Array.IndexOf(fieldPage.Columns.ToArray(), "fieldKey");
                    int typeIndex = Array.IndexOf(fieldPage.Columns.ToArray(), "fieldType");
                    if (keyIndex >= 0 && typeIndex >= 0)
                        for (int r = 0; r < fieldPage.RowCount; r++)
                            items.Add(new Text(fieldPage.GetValue(r, keyIndex).DisplayText(60) + " · " +
                                fieldPage.GetValue(r, typeIndex).DisplayText(30)) { Class = "note" });
                }
                items.Add(ActionButton("load-series", "加载序列", () => StartQuery(QueryAction.Series), !busy));
                foreach (var key in ColumnValues(_series.Value, "key"))
                    items.Add(new Text(new ResultValue(ResultValueKind.String, key).DisplayText(100)) { Class = "note" });
                items.Add(ActionButton("load-tags", "加载标签键", () => StartQuery(QueryAction.Tags), !busy));
                foreach (var key in ColumnValues(_tags.Value, "tagKey"))
                    items.Add(ActionButton("tag-" + key, "标签 · " + new ResultValue(ResultValueKind.String, key).DisplayText(60),
                        () => SetTag(key), !busy, key == _tagKey.Value));
                if (!string.IsNullOrEmpty(_tagKey.Value))
                {
                    items.Add(ActionButton("refresh-tag-values", "刷新标签值", () => StartQuery(QueryAction.Values), !busy));
                    foreach (var value in ColumnValues(_tagValues.Value, "value"))
                        items.Add(new Text("  " + new ResultValue(ResultValueKind.String, value).DisplayText(80)) { Class = "note" });
                }
            }
        }
        return new Div { Class = "scroll", Children = [..items] };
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
        var sessions = _sessions.Value.Select(session => (Node)ActionButton("session-" + session.Id.ToString("N"),
            session.Profile.Name + " · " + session.Id.ToString("N")[..4], () => ActivateSession(session), !_mutating.Value,
            ReferenceEquals(_active.Value, session))).ToList();
        if (sessions.Count == 0) sessions.Add(new Text("暂无打开的会话") { Class = "note" });
        var databases = _databases.Value.Take(200).Select(x => (Node)new Text(x)).ToList();
        if (databases.Count == 0) databases.Add(new Text("测试通过后在此显示数据库。") { Class = "note" });
        return new Div { Class = "page", Children = [
            new Div { Class = "header", Children = [
                new Text("InfluxdbManager") { Class = "title" },
                new Text("连接管理 · InfluxDB 1.x / MiniInflux") { Class = "note" },
                new Div { Class="row", Children=[ActionButton("configuration-settings","系统设置 / 关于",OpenSettings,!busy&&!_queryMode.Value), ActionButton("configuration-import","导入连接",()=>StartArchive(true),!busy&&!_queryMode.Value&&_canSave.Value), ActionButton("configuration-export","导出连接",()=>StartArchive(false),!busy&&!_queryMode.Value&&_canSave.Value)] }
            ] },
            new Div { Class = "workspace", Children = [
                new Div { Class = "side", Children = [
                    new Text("打开的会话") { Class = "section" },
                    new Div { Class = "database-list", Children = [..sessions] },
                    new Text(_queryMode.Value ? "对象浏览" : "我的连接") { Class = "section" },
                    new Div { Class = "row", Children = [
                        ActionButton("new", "新建", New, !_mutating.Value, accent: true),
                        ActionButton("copy", "复制", Copy, selected && !busy && !_queryMode.Value)
                    ] },
                    _queryMode.Value ? BuildObjectTree() : new Div { Class = "scroll", Children = [.. buttons] },
                    new Div { Class = "row", Children = [
                        ActionButton("up", "上移", () => Move(-1), selected && !busy && _canSave.Value && !_queryMode.Value),
                        ActionButton("down", "下移", () => Move(1), selected && !busy && _canSave.Value && !_queryMode.Value),
                        ActionButton("delete", _confirmDelete.Value ? "确认删除" : "删除", Remove, selected && !busy && _canSave.Value && !_queryMode.Value)
                    ] }
                ] },
                _queryMode.Value ? (_managementMode.Value ? BuildManagementPanel() : BuildQueryPanel()) : _configurationMode.Value ? BuildConfigurationPanel() : new Div { Class = "panel", Children = [
                    new Text(selected ? "编辑连接" : "新建连接") { Class = "section" },
                    Field("连接名称", "name", d.Name, v => Change(x => x with { Name = v }), !busy),
                    Field("服务地址（含端口或反向代理路径）", "address", d.Address, v => Change(x => x with { Address = v, Password = "", AllowHttpAuth = false }), !busy),
                    Field("指定数据库（可留空）", "database", d.Database, v => Change(x => x with { Database = v }), !busy),
                    new CheckBoxCtl { Id = "mini-backend", IsChecked = d.MiniInflux, IsEnabled = !busy,
                        IsCheckedChanged = v => Change(x => x with { MiniInflux = v == true }),
                        Children = [new Text("后端为 MiniInflux（使用兼容管理选项）")] },
                    new CheckBoxCtl { Id = "token-auth", IsChecked = d.UseToken, IsEnabled = !busy,
                        IsCheckedChanged = v => Change(x => x with { UseToken = v == true, MiniInflux = v == true || x.MiniInflux, User = "", Password = "", AllowHttpAuth = false }),
                        Children = [new Text("使用 MiniInflux 命名 Token（Bearer）")] },
                    Field("用户名（可留空）", "user", d.User, v => Change(x => x with { User = v, Password = "", AllowHttpAuth = false }), !busy && !d.UseToken),
                    Field(d.UseToken ? "Token（不保存）" : "密码（仅当前连接编辑会话，不保存）", "password", d.Password, v => Change(x => x with { Password = v }), !busy, true),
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
            new Text("Native AOT · 默认只读查询 · 管理变更需明确确认") { Class = "note" }
        ] };
    }
}
