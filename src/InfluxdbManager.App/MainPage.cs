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

    // Status text is shared by the status bar and dialog footers. Any plain
    // assignment clears the failure tone so a later success cannot keep a red
    // bar, while explicit failures opt in through Fail().
    private sealed class StatusText(string initial)
    {
        private readonly State<string> _text = new(initial);
        internal State<bool> Failed { get; } = new(false);
        internal string Value
        {
            get => _text.Value;
            set { _text.Value = value; if (Failed.Value) Failed.Value = false; }
        }
        internal void Fail(string message) { Value = message; Failed.Value = true; }
    }
    private void Fail(string message) => _status.Fail(message);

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
    private bool _credentialReadFailed;
    private readonly State<Guid?> _selected = new((Guid?)null);
    private readonly State<bool> _canSave = new(false);
    private readonly State<bool> _busy = new(false);
    private readonly State<bool> _confirmDelete = new(false);
    private readonly StatusText _status = new("就绪");
    private readonly State<IReadOnlyList<string>> _databases = new(Array.Empty<string>());
    private sealed record ResultCellSelection(int Batch,int Row,int Col,ResultValue Value,string Column,long Number);
    private sealed record WorkspaceSnapshot(string Database, string Measurement, string Tag, string Filter, int MeasurementOffset,
        IReadOnlyList<string> Databases, IReadOnlyList<string> Measurements,
        QueryResultPage? Retention, QueryResultPage? Fields, QueryResultPage? Tags, QueryResultPage? Values, QueryResultPage? Series,
        QueryResultPage? Result, int RowOffset, double ColumnOffset, ResultCellSelection? Cell, string Status,
        string Sql = "", IReadOnlyList<QueryStreamChunk>? StreamPages = null, int StreamIndex = 0,
        QueryStreamChunk? DiskChunk = null, int DiskIndex = 0, long? ElapsedMs = null,
        int FieldOffset=0,int TagOffset=0,int ValueOffset=0,int SeriesOffset=0,bool StatusFailed=false);

    // Each document owns its editor history, immutable result snapshot and spool.
    // A connection owns the HTTP client and a bounded set of documents.
    private sealed class QueryTab(int number) : IDisposable
    {
        public int Number { get; }=number;
        public WorkspaceSnapshot? Snapshot { get; set; }
        public QueryResultSpool? Cache { get; private set; }
        public IReadOnlyDictionary<int,QueryStreamChunk> Decoded { get; set; }=new Dictionary<int,QueryStreamChunk>();
        public bool DatabasesLoaded { get;set; }
        public bool MeasurementsLoaded { get;set; }
        public EditorSession Editor { get; }=new();
        public HashSet<ResultRowRef> SelectedRows {get;}=new();
        public ResultTimeMode? TimeMode {get;set;}
        public QueryResultPage? SortPage {get;set;}
        public int SortColumn {get;set;}=-1;
        public bool SortDescending {get;set;}
        public int[]? SortOrder {get;set;}
        public int PageSize {get;set;}=DefaultResultPageSize;
        public ResultColumnLayout? ColumnLayout {get;set;}
        public void ReplaceCache(QueryResultSpool? next)
        {
            if (ReferenceEquals(Cache, next)) return;
            var previous = Cache; Cache = next; Decoded=new Dictionary<int,QueryStreamChunk>(); previous?.Dispose();
        }
        public void Dispose() { Snapshot = null; ReplaceCache(null); }
    }
    private sealed class WorkspaceSession(Guid? savedId, ConnectionProfile profile, InfluxHttpClient client) : IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Guid? SavedId { get; } = savedId;
        public ConnectionProfile Profile { get; } = profile;
        public InfluxHttpClient Client { get; } = client;
        public QueryTab Tab { get; set; }=new(1);
        public List<QueryTab> Tabs {get;}=[];
        public int NextTabNumber {get;set;}=2;
        public WorkspaceSnapshot? Snapshot {get=>Tab.Snapshot;set=>Tab.Snapshot=value;}
        public QueryResultSpool? Cache=>Tab.Cache;
        public IReadOnlyDictionary<int,QueryStreamChunk> Decoded {get=>Tab.Decoded;set=>Tab.Decoded=value;}
        public bool TreeSessionCollapsed {get;set;}
        public Dictionary<string,MeasurementBranch> Branches {get;}=new(StringComparer.Ordinal);
        public long BranchClock {get;set;}
        public bool DatabasesLoaded {get=>Tab.DatabasesLoaded;set=>Tab.DatabasesLoaded=value;}
        public bool MeasurementsLoaded {get=>Tab.MeasurementsLoaded;set=>Tab.MeasurementsLoaded=value;}
        public EditorSession Editor=>Tab.Editor;
        public HashSet<ResultRowRef> SelectedRows=>Tab.SelectedRows;
        public ResultTimeMode? TimeMode {get=>Tab.TimeMode;set=>Tab.TimeMode=value;}
        public QueryResultPage? SortPage {get=>Tab.SortPage;set=>Tab.SortPage=value;}
        public int SortColumn {get=>Tab.SortColumn;set=>Tab.SortColumn=value;}
        public bool SortDescending {get=>Tab.SortDescending;set=>Tab.SortDescending=value;}
        public int[]? SortOrder {get=>Tab.SortOrder;set=>Tab.SortOrder=value;}
        public void ReplaceCache(QueryResultSpool? next)=>Tab.ReplaceCache(next);
        public void Dispose(){foreach(var tab in Tabs)tab.Dispose();Client.Dispose();}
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
    private readonly State<int> _fieldMetaOffset=new(0),_tagMetaOffset=new(0),_valueMetaOffset=new(0),_seriesMetaOffset=new(0);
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
    private readonly State<string> _resultRowJump = new("1");
    private const int DefaultResultPageSize=1000;
    private readonly State<int> _resultPageSize = new(DefaultResultPageSize);
    private static readonly int[] ResultPageSizes=[DefaultResultPageSize,2000,5000,10000,20000,50000,100000];
    private readonly State<bool> _fileOperation = new(false);
    private TimeSpan FullQueryTimeout => TimeSpan.FromMinutes(_settings.Value.FullQueryMinutes);
    private const int StreamPageLimit = 16, StreamCellLimit = 64_000, StreamTextLimit = 2 * 1024 * 1024;
    private readonly State<int> _rowOffset = new(0);
    private readonly State<double> _columnOffset = new(0);
    private readonly State<ResultCellSelection?> _cell = new((ResultCellSelection?)null);
    private readonly State<long?> _resultElapsedMs=new((long?)null);
    private const int RowWindow = 25;
    private string _revision = "";
    private CancellationTokenSource? _request;
    private long _generation;

    protected override void OnMount()
    {
        if(Root is{} root)root.LayoutCompleted+=ObserveResultViewport;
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
            Fail("连接配置读取失败。为保护原文件，本次不允许保存或删除，可测试临时连接。");
        }
    }

    protected override void OnUnmount()
    {
        if(Root is{} root)root.LayoutCompleted-=ObserveResultViewport;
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
        _scrollReading=false;_pendingScrollRow=null;_scrollSyncVersion++;_syncingScroll=false;
        var pending = _request;
        _request = null;
        try { pending?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ClearTest()
    {
        CloseMetadataView();_treeSelection.Value=null;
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
        _fieldMetaOffset.Value=_tagMetaOffset.Value=_valueMetaOffset.Value=_seriesMetaOffset.Value=0;
    }

    private void ResetResult(bool dropCache = false)
    {
        if (dropCache) { _active.Value?.ReplaceCache(null); _active.Value?.SelectedRows.Clear(); if(_active.Value is{} reset){reset.SortPage=null;reset.SortOrder=null;} _editorRevision.Value++; }
        _diskChunk.Value = null;
        _diskIndex.Value = 0;
        _diskJump.Value = "1";_groupJump.Value="1";_resultRowJump.Value="1";
        _result.Value = null;_resultElapsedMs.Value=null;
        _streamPages.Value = Array.Empty<QueryStreamChunk>();_indexedPreview=null;_previewSetIndex=null;
        _streamIndex.Value = 0;
        _rowOffset.Value = 0; _columnOffset.Value = 0;
        if(dropCache && _active.Value is{} active)active.Tab.ColumnLayout=null;
        _cell.Value = null;
    }

    private void New()
    {
        if (_mutating.Value) return;
        SuspendWorkspaceForDialog();
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = null;
        _draft.Value = new Draft();_credentialReadFailed=false;SyncEndpoint();
        _connectionDialog.Value=ConnectionDialog.Edit;
        _status.Value = "填写连接信息后保存或测试。";
    }

    private void Select(SavedConnection entry)
    {
        if (_mutating.Value) return;
        SuspendWorkspaceForDialog();
        ClearTest();
        _queryMode.Value = false;
        _selected.Value = entry.Id;
        var p = entry.Profile;
        bool loaded = _store.TryReadCredential(entry, out var password);
        _credentialReadFailed = entry.ProtectedCredential is not null && !loaded;
        _draft.Value = new Draft(p.Name, p.Address, p.Database ?? "", p.UserName ?? "", password, loaded && entry.AllowHttpAuth, p.UseToken, p.MiniInflux);
        SyncEndpoint();_connectionDialog.Value=ConnectionDialog.List;
        if (_credentialReadFailed) Fail("保存的凭据无法解密，请重新输入并保存。");
        else _status.Value = "已选择连接。密码/Token 保存在当前 Windows 用户的加密配置中。";
    }

    private void Change(Func<Draft, Draft> update)
    {
        if (_busy.Value) return;
        var current = _draft.Value;
        var next = update(current);
        if (next == current) return;
        if (next.Password != current.Password || next.Address != current.Address || next.User != current.User || next.UseToken != current.UseToken || next.MiniInflux != current.MiniInflux) _credentialReadFailed=false;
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
        _credentialReadFailed=false;
        SyncEndpoint();_connectionDialog.Value=ConnectionDialog.Edit;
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
        catch (ArgumentException) { Fail("连接地址或名称无效，请检查 HTTP(S) 地址与字段。"); }
        catch (InvalidDataException) { Fail("名称重复、字段无效或连接数量超出限制。"); }
        catch (InvalidOperationException) { Fail("配置在其他进程中已改变，请重启后再修改。"); }
        catch { Fail("保存失败，原有配置未被替换。请检查磁盘或文件权限。"); }
        return false;
    }

    private void Save()
    {
        if (_busy.Value || !_canSave.Value || _queryMode.Value) return;
        if (_credentialReadFailed) { Fail("原认证信息无法解密，请重新输入凭据后保存。"); return; }
        ClearTest();
        var id = _selected.Value ?? Guid.NewGuid();
        var profile = _draft.Value.Profile();
        var next = _items.Value.ToList();
        var at = next.FindIndex(x => x.Id == id);
        var previous = at < 0 ? null : next[at];
        SavedConnection entry;
        try
        {
            var candidate = previous is not null ? previous with { Profile = profile } : new SavedConnection(id, profile);
            entry = _store.WithCredential(candidate, _draft.Value.Password, _draft.Value.AllowHttpAuth);
        }
        catch (ArgumentException) { Fail("认证或连接字段无效，请检查用户名、密码和 Token。"); return; }
        catch { Fail("凭据加密失败，未保存任何连接修改。请检查 Windows 用户环境。"); return; }
        if (at < 0) next.Add(entry); else next[at] = entry;
        if (!Persist(next)) return;
        bool credentialsChanged = previous is not null &&
            (previous.ProtectedCredential != entry.ProtectedCredential || previous.AllowHttpAuth != entry.AllowHttpAuth);
        CloseSavedSessions(id, credentialsChanged ? null : profile);
        _selected.Value = id;
        _draft.Value = _draft.Value with { Name = profile.Name, Address = profile.Address };
        SyncEndpoint();_connectionDialog.Value=ConnectionDialog.List;
        _status.Value = entry.ProtectedCredential is null ? "连接已保存。" : "连接已保存；认证信息已在本机加密保存。";
    }

    private void Remove()
    {
        if (_selected.Value is not Guid id || !_items.Value.Any(x=>x.Id==id) || !_canSave.Value || _busy.Value || _queryMode.Value) return;
        _confirmDelete.Value=true;
        _status.Value="请在二次确认弹窗核对本地连接。";
    }
    private void ConfirmRemove(Guid id)
    {
        if(!_confirmDelete.Value||_selected.Value!=id||!_canSave.Value||_busy.Value||_queryMode.Value||!_items.Value.Any(x=>x.Id==id))return;
        ClearTest();
        if (!Persist(_items.Value.Where(x => x.Id != id))) return;
        CloseSavedSessions(id, null);
        _selected.Value=null;_draft.Value=new();_credentialReadFailed=false;SyncEndpoint();_connectionDialog.Value=ConnectionDialog.List;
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

    private void StartTest()=>StartTest(false);
    private void StartPing()=>StartTest(true);
    private void StartTest(bool pingOnly)
    {
        if (_busy.Value) return;
        ClearTest();
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { Fail("UI 调度器不可用。"); return; }
        var draft = _draft.Value;
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        _busy.Value = true;
        _status.Value = pingOnly?"正在 Ping（不发送认证信息）…":"正在 Ping 并验证数据库元数据权限…";
        _ = TestAsync(draft, source, generation, dispatcher,pingOnly);
    }

    private async Task TestAsync(Draft draft, CancellationTokenSource source, long generation, IDispatcher dispatcher,bool pingOnly)
    {
        string status;
        bool failed = false;
        IReadOnlyList<string> names = Array.Empty<string>();
        try
        {
            using var client = new InfluxHttpClient(pingOnly?draft.Profile() with { UserName=null,UseToken=false }:draft.Profile(), pingOnly?"":draft.Password, !pingOnly&&draft.AllowHttpAuth, TimeSpan.FromSeconds(_settings.Value.MetadataTimeoutSeconds));
            var ping = await client.PingAsync(source.Token).ConfigureAwait(false);
            var pingText = $"Ping {ping.Latency.TotalMilliseconds:F0} ms · 版本 {ping.Version ?? "未知"}";
            if(pingOnly)status=pingText+" · 服务可达，未验证数据库权限。";
            else if (string.IsNullOrWhiteSpace(draft.Database))
            {
                var all = await client.ListDatabasesAsync(source.Token).ConfigureAwait(false);
                names = all;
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
            failed = true;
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
        catch (ArgumentException) { failed = true; status = "连接地址、用户名或认证方式无效。HTTP 认证需显式允许。"; }
        catch { failed = true; status = "连接测试失败。"; }
        finally { source.Dispose(); }

        // All completion and generation checks take place on the owning UI thread.
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation) return;
                _request = null;
                _busy.Value = false;
                if (failed) _status.Fail(status); else _status.Value = status;
                _databases.Value = names;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void SaveWorkspace()
    {
        if (_active.Value is not { } session) return;
        session.Tab.PageSize=_resultPageSize.Value;
        session.Snapshot = new(_queryDatabase.Value, _measurement.Value, _tagKey.Value, _treeFilter.Value, _measurementOffset.Value, _databases.Value, _measurements.Value,
            _retention.Value, _fields.Value, _tags.Value, _tagValues.Value, _series.Value, _result.Value,
            _rowOffset.Value, _columnOffset.Value, _cell.Value,
            _busy.Value ? "旧请求已取消，保留已收到的结果，可重新加载。" : _status.Value,
            _sql.Value, _streamPages.Value, _streamIndex.Value, _diskChunk.Value, _diskIndex.Value, _resultElapsedMs.Value,
            _fieldMetaOffset.Value,_tagMetaOffset.Value,_valueMetaOffset.Value,_seriesMetaOffset.Value,!_busy.Value&&_status.Failed.Value);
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
        if (_sessions.Value.Count >= 8 || _sessions.Value.Sum(s=>s.Tabs.Count)>=MaxTabsTotal) { Fail("最多同时打开 8 个连接、16 个查询标签页，请先关闭一个。"); return; }
        var draft = _draft.Value;
        try
        {
            var profile = draft.Profile();
            var client = new InfluxHttpClient(profile, draft.Password, draft.AllowHttpAuth, TimeSpan.FromSeconds(_settings.Value.MetadataTimeoutSeconds));
            var session = new WorkspaceSession(_selected.Value, profile, client){DatabasesLoaded=profile.Database is not null||_databases.Value.Count>0};
            session.Tabs.Add(session.Tab);
            session.Snapshot = new(profile.Database ?? "", "", "", "", 0,
                profile.Database is not null ? [profile.Database] : _databases.Value,
                [], null, null, null, null, null, null, 0, 0, null,
                "已打开会话，正在准备数据库对象。");
            _sessions.Value = [.._sessions.Value, session];
            _draft.Value = draft with { Password = "", AllowHttpAuth = false };
            _connectionDialog.Value=ConnectionDialog.None;_returnSession=null;
            ActivateSession(session);
            // Metadata is read-only, bounded and uses the just-created session. A permission
            // or network failure is shown without an implicit write or closing other sessions.
            if(profile.Database is not null)LoadMeasurementPage(0);
            else if(!session.DatabasesLoaded)StartQuery(QueryAction.Databases);
            else _status.Value="已加载数据库，选择数据库以展开测量。";
        }
        catch (ArgumentException) { Fail("连接信息无效；HTTP 认证需显式允许。"); }
        catch { Fail("无法打开查询会话。"); }
    }

    private void ActivateSession(WorkspaceSession session)
    {
        if (_mutating.Value) return;
        if (!_sessions.Value.Contains(session) || ReferenceEquals(_active.Value, session)) return;
        LeaveWorkspace();
        ClearTest();
        _connectionDialog.Value=ConnectionDialog.None;_returnSession=null;
        _active.Value = session;
        _queryMode.Value = true;
        RestoreTab(session);
    }

    private void RestoreTab(WorkspaceSession session)
    {
        var state = session.Snapshot!;
        _resultPageSize.Value=session.Tab.PageSize;
        _queryDatabase.Value = state.Database; _measurement.Value = state.Measurement; _tagKey.Value = state.Tag;
        SelectTreeTarget(string.IsNullOrEmpty(state.Database)?new(session):new(session,state.Database,string.IsNullOrEmpty(state.Measurement)?null:state.Measurement));
        _treeFilter.Value = state.Filter; _measurementOffset.Value = state.MeasurementOffset;
        _databases.Value = state.Databases; ApplyBranchToQuery(session,state.Database);
        _retention.Value = state.Retention; _fields.Value = state.Fields; _tags.Value = state.Tags; _tagValues.Value = state.Values; _series.Value = state.Series;
        _fieldMetaOffset.Value=state.FieldOffset;_tagMetaOffset.Value=state.TagOffset;_valueMetaOffset.Value=state.ValueOffset;_seriesMetaOffset.Value=state.SeriesOffset;
        _result.Value = state.Result; _rowOffset.Value = state.RowOffset; _columnOffset.Value = state.ColumnOffset; _cell.Value = state.Cell;
        CloseEditorTransient();
        _sql.Value = state.Sql; _streamPages.Value = state.StreamPages ?? []; _streamIndex.Value = state.StreamIndex;
        _diskChunk.Value = state.DiskChunk; _diskIndex.Value = state.DiskIndex;_resultElapsedMs.Value=state.ElapsedMs;
        SyncResultNavigation();
        if(state.StatusFailed)Fail(state.Status);else _status.Value = state.Status;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
        var tab=session.Tab;var generation=_generation;int start=tab.Editor.Start,end=tab.Editor.End;
        dispatcher?.Post(()=>{if(generation==_generation&&ReferenceEquals(_active.Value,session)&&ReferenceEquals(session.Tab,tab)&&EditorInput() is{} input)input.SetSelectionRange(Math.Clamp(start,0,_sql.Value.Length),Math.Clamp(end,0,_sql.Value.Length));});
    }

    private void CloseSession(WorkspaceSession session)
    {
        if (_mutating.Value) return;
        if (!_sessions.Value.Contains(session)) return;
        if (ReferenceEquals(_active.Value, session)) LeaveWorkspace();
        _sessions.Value = _sessions.Value.Where(s => !ReferenceEquals(s, session)).ToArray();
        session.Dispose();
        if(_treeSelection.Value?.Session==session)
            _treeSelection.Value=_active.Value is{} current?new(current,string.IsNullOrEmpty(_queryDatabase.Value)?null:_queryDatabase.Value,string.IsNullOrEmpty(_measurement.Value)?null:_measurement.Value):null;
        if (!_queryMode.Value) _status.Value = "查询会话已关闭。";
    }

    private void CloseSavedSessions(Guid id, ConnectionProfile? replacement)
    {
        foreach (var session in _sessions.Value.Where(s => s.SavedId == id && s.Profile != replacement).ToArray())
            CloseSession(session);
    }

    private void BackToConnection()=>ShowConnectionManager();

    private void SetQueryDatabase(string database)
    {
        if (_busy.Value || _managementMode.Value || database == _queryDatabase.Value || _active.Value is not { } session) return;
        if (session.Profile.Database is { } scope && !string.Equals(scope, database, StringComparison.Ordinal)) return;
        InvalidateRequest();
        _measurements.Value = [];
        _measurementOffset.Value = 0;
        _retention.Value = null;
        ResetMeasurementObjects();
        ResetResult(dropCache: true);
        _queryDatabase.Value = database;
        CloseMetadataView();SelectTreeTarget(string.IsNullOrWhiteSpace(database)?new(session):new(session,database));
        ApplyBranchToQuery(session,database);
        CloseEditorTransient();
        _managementDraft.Value = new();
        ResetAdvanced();
        DisposeWritePlan();
        _measurement.Value = "";
        _status.Value = "数据库已切换，旧元数据与结果已清除。";
    }

    private void SetMeasurement(string measurement)
    {
        if (_busy.Value || _managementMode.Value || measurement == _measurement.Value) return;
        InvalidateRequest();
        ResetResult(dropCache: true);
        ResetMeasurementObjects();
        _measurement.Value = measurement;
        CloseMetadataView();
        if(_active.Value is {} currentSession){SelectTreeTarget(string.IsNullOrEmpty(_queryDatabase.Value)?new(currentSession):new(currentSession,_queryDatabase.Value,string.IsNullOrEmpty(measurement)?null:measurement));}
        CloseEditorTransient();
        ClearAdvancedResults();
        DisposeWritePlan();
        _pendingManagement.Value = null;
        _status.Value = "测量已切换，旧元数据与结果已清除。";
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
        if(_active.Value is{} s)LoadTreeBranch(s,_queryDatabase.Value,offset);
    }

    private void StartQuery(QueryAction action,int metadataOffset=0)
    {
        if (_busy.Value || _managementMode.Value&&action==QueryAction.Preview || _active.Value is not { } session || metadataOffset is <0 or >1_000_000) return;
        if(action==QueryAction.Measurements){LoadMeasurementPage(_measurementOffset.Value);return;}
        InvalidateRequest();
        // Refresh clears only data owned by the refreshed node, not unrelated session state.
        switch (action)
        {
            case QueryAction.Databases: SynchronizeDatabaseList(session,_databases.Value,false);ClearTreeBranches(session); break;
            case QueryAction.Retention: _retention.Value = null; break;
            case QueryAction.Fields: _fields.Value = null;_fieldMetaOffset.Value=metadataOffset; break;
            case QueryAction.Tags: _tags.Value = null; _tagValues.Value = null; _tagKey.Value = "";_tagMetaOffset.Value=metadataOffset;_valueMetaOffset.Value=0; break;
            case QueryAction.Values: _tagValues.Value = null;_valueMetaOffset.Value=metadataOffset; break;
            case QueryAction.Series: _series.Value = null;_seriesMetaOffset.Value=metadataOffset; break;
            case QueryAction.Preview: CloseMetadataView();ResetResult(dropCache: true); break;
        }
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { Fail("UI 调度器不可用。"); return; }
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        _busy.Value = true;
        _status.Value = action == QueryAction.Preview ? "正在读取最新 200 行…" : "正在加载元数据…";
        _ = QueryAsync(session, _queryDatabase.Value, _measurement.Value, _tagKey.Value, _measurementOffset.Value, metadataOffset, action, source, generation, dispatcher);
    }

    private async Task QueryAsync(WorkspaceSession session, string db, string measurement, string tag, int measurementOffset, int metadataOffset, QueryAction action,
        CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        string status;
        bool failed = false;
        IReadOnlyList<string>? names = null;
        QueryResultPage? page = null;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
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
                    status = $"测量列表：{names.Count} 项（偏移 {measurementOffset}，每页最多 200 项）";
                    break;
                case QueryAction.Retention:
                    page = await client.ListRetentionPoliciesAsync(db, source.Token).ConfigureAwait(false);
                    status = $"保留策略：{page.RowCount} 项";
                    break;
                case QueryAction.Fields:
                    page = await client.ListFieldKeysPageAsync(db, measurement, metadataOffset, source.Token).ConfigureAwait(false);
                    status = $"字段：{page.RowCount} 项（偏移 {metadataOffset}）";
                    break;
                case QueryAction.Tags:
                    page = await client.ListTagKeysPageAsync(db, measurement, metadataOffset, source.Token).ConfigureAwait(false);
                    status = $"标签键：{page.RowCount} 项（偏移 {metadataOffset}）";
                    break;
                case QueryAction.Series:
                    page = await client.ListMeasurementSeriesPageAsync(db, measurement, metadataOffset, source.Token).ConfigureAwait(false);
                    status = $"序列：{page.RowCount} 项（偏移 {metadataOffset}）";
                    break;
                case QueryAction.Values:
                    page = await client.ListTagValuesPageAsync(db, measurement, tag, metadataOffset, source.Token).ConfigureAwait(false);
                    status = $"标签值：{page.RowCount} 项（偏移 {metadataOffset}）";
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
            failed = true;
            status = ex.Failure switch
            {
                InfluxFailure.HttpStatus when (int?)ex.StatusCode is 401 or 403 => "认证失败或无查询权限。",
                InfluxFailure.Timeout => "查询超时。",
                InfluxFailure.Network => "网络或 TLS 验证失败。",
                InfluxFailure.ResponseTooLarge => "响应超出有界容量，请缩小查询范围。",
                InfluxFailure.ServerError => "服务器拒绝查询，请检查数据库、测量和权限。",
                _ => "查询失败或响应格式不受支持。"
            };
        }
        catch (ArgumentException) { failed = true; status = "请检查数据库、测量或标签名称。"; }
        catch (InvalidOperationException) { failed = true; status = "指定数据库不在当前连接的作用域内。"; }
        catch { failed = true; status = "查询失败。"; }
        finally { source.Dispose(); }
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, session)) return;
                _request = null;
                _busy.Value = false;
                if (failed) _status.Fail(status); else _status.Value = status;
                switch (action)
                {
                    case QueryAction.Databases: if (names is not null) {session.DatabasesLoaded=true;_databases.Value = names;PruneTreeBranches(session,names);SynchronizeDatabaseList(session,names);} break;
                    case QueryAction.Measurements: if (names is not null) CompleteBranch(session,db,measurementOffset,names); break;
                    case QueryAction.Retention: _retention.Value = page; break;
                    case QueryAction.Fields: _fields.Value = page; break;
                    case QueryAction.Tags: _tags.Value = page; break;
                    case QueryAction.Values: _tagValues.Value = page; break;
                    case QueryAction.Series: _series.Value = page; break;
                    case QueryAction.Preview: _result.Value = page;_resultElapsedMs.Value=page is not null?elapsed.ElapsedMilliseconds:null;SyncResultNavigation();break;
                }
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void SetSql(string sql)
    {
        if (_busy.Value || _managementMode.Value || sql == _sql.Value) return;
        if(sql.Length>InfluxQlEditor.MaxDocumentChars){Fail("编辑文档最多 64 Ki 字符。");_editorRevision.Value++;return;}
        if(!_applyingEditor&&_active.Value is{} session)session.Editor.RecordUndo(_sql.Value);
        _sql.Value = sql;
        if(_suggestionsOpen.Value)UpdateEditorSuggestions(false);
        _editorRevision.Value++;
        ResetResult(dropCache: true);
        _status.Value = "查询文本已修改，旧结果已清除。";
    }

    private void GenerateSql()
    {
        if (string.IsNullOrWhiteSpace(_measurement.Value)) { Fail("请先选择或输入测量。"); return; }
        var m = _measurement.Value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        SetSql("SELECT * FROM \"" + m + "\" ORDER BY time DESC LIMIT 200");
    }

    private void SelectStreamPage(int index, int row=0,bool syncScroll=true)
    {
        var pages = _streamPages.Value;
        if (index < 0 || index >= pages.Count) return;
        int previousGroup=ResultPosition.GroupIndex;
        _streamIndex.Value = index;
        _result.Value = pages[index].Page;
        _rowOffset.Value = Math.Clamp(row,0,Math.Max(0,pages[index].Page.RowCount-1));
        if(previousGroup!=ResultPosition.GroupIndex)_columnOffset.Value=0;
        SyncResultNavigation(syncScroll);
        if(syncScroll)_cell.Value = null;
    }

    // Normal execution reads all rows into a bounded disk cache, rather than silently truncating at the preview limit.
    private void StartStreamQuery()=>StartDiskQuery(false);
    private void StartStreamQuery(bool current)=>StartDiskQuery(current);
    private void StartPreviewQuery()=>StartPreviewQuery(false);
    private void StartPreviewQuery(bool current)
    {
        if(_managementMode.Value)return;
        if(!_busy.Value)CloseMetadataView();
        if (_busy.Value || _active.Value is not { } session) return;
        var statements=PrepareEditorStatements(session,current);if(statements is null)return;
        InvalidateRequest();
        ResetResult(dropCache: true);
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { Fail("UI 调度器不可用。"); return; }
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
        bool failed = false;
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
            failed = true;
            status = "查询中断：" + (ex.Failure switch
            {
                InfluxFailure.HttpStatus when (int?)ex.StatusCode is 401 or 403 => "认证失败或无查询权限。",
                InfluxFailure.HttpStatus => $"服务器 HTTP {(int?)ex.StatusCode}。",
                InfluxFailure.Timeout => "查询超时。",
                InfluxFailure.Network => "网络或 TLS 验证失败。",
                InfluxFailure.ServerError => "服务器拒绝查询。",
                InfluxFailure.TargetMissing => "当前库未找到或无法核实指定保留策略。",
                InfluxFailure.ResponseTooLarge => "单批响应超过容量上限。",
                _ => "响应不完整或格式无效。"
            }) + $" 已保留 {chunks.Count} 批 / {rowCount} 行。";
        }
        catch (ArgumentException) { failed = true; status = "查询或数据库参数无效。"; }
        catch (InvalidOperationException) { failed = true; status = "查询连接已不可用或超出数据库作用域。"; }
        catch { failed = true; status = "查询失败；保留已收到的部分结果。"; }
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
                _resultElapsedMs.Value=finalPages.Length>0?timer.ElapsedMilliseconds:null;
                if (wasEmpty && finalPages.Length > 0) SelectStreamPage(0);
                if (failed) _status.Fail(status); else _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void StartDiskQuery()=>StartDiskQuery(false);
    private void StartDiskQuery(bool current)
    {
        if(_managementMode.Value)return;
        if(!_busy.Value)CloseMetadataView();
        if (_busy.Value || _active.Value is not { } session) return;
        var statements=PrepareEditorStatements(session,current);if(statements is null)return;
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (dispatcher is null) { Fail("UI 调度器不可用。"); return; }
        InvalidateRequest();
        var source = new CancellationTokenSource();
        _request = source;
        var generation = _generation;
        var db = _queryDatabase.Value;var timeout=FullQueryTimeout;
        _busy.Value = true; _fileOperation.Value = true;
        _status.Value = "正在执行查询（完整读取，临时缓存），未完成前保留原结果…";
        RecordEditorHistory(session,statements);
        _ = Task.Run(() => DiskQueryAsync(session, db, statements, timeout, source, generation, dispatcher));
    }

    private async Task DiskQueryAsync(WorkspaceSession session, string db, IReadOnlyList<EditorStatement> statements, TimeSpan timeout,
        CancellationTokenSource source, long generation, IDispatcher dispatcher)
    {
        QueryResultSpool? spool = null;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        string status;
        bool failed = false;
        QueryStreamChunk? first = null;
        int firstIndex=0;
        IReadOnlyDictionary<int,QueryStreamChunk> firstWindow=new Dictionary<int,QueryStreamChunk>();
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
                    var display = $"缓存中：已读取 {spool.RowCount:N0} 行 · {spool.ResultSets.Groups.Count:N0} 个结果集 / {spool.Bytes / 1048576.0:F1} MiB";
                    dispatcher.Post(() => { if (generation == _generation && ReferenceEquals(_active.Value, session)) _status.Value = display; });
                    progress.Restart();
                }
            }
            await spool.CompleteAsync(source.Token).ConfigureAwait(false);
            if(spool.PageCount>0)
            {
                var group=spool.ResultSets.Groups[0];
                firstIndex=group.RowCount>0?group.LocateRow(0).PhysicalIndex:group.Pages[0];
                firstWindow=await DecodeWindowAsync(spool,firstIndex,0,null,source.Token).ConfigureAwait(false);
                first=firstWindow[firstIndex];
            }
            source.Token.ThrowIfCancellationRequested();
            complete = true;
            status = $"查询完成：{spool.ResultSets.Groups.Count:N0} 个结果集 / {spool.RowCount:N0} 行 · {spool.Bytes / 1048576.0:F1} MiB";
        }
        catch (OperationCanceledException) { status = "已取消磁盘读取，保留原结果。"; }
        catch (InvalidDataException) { failed = true; status = "达到磁盘缓存容量或格式限制，保留原结果；可直接流式导出。"; }
        catch (InfluxClientException ex) { failed = true; status = ex.Failure==InfluxFailure.TargetMissing?"当前库未找到或无法核实指定保留策略，保留原结果。":"查询中断（" + ex.Failure + "），保留原结果。"; }
        catch { failed = true; status = "磁盘读取失败，保留原结果。"; }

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
                    session.ReplaceCache(ready);session.Decoded=firstWindow;
                    _diskIndex.Value=firstIndex;_diskChunk.Value = first;
                    _result.Value = first?.Page;_resultElapsedMs.Value=elapsed.ElapsedMilliseconds;SyncResultNavigation();
                }
                if (failed) _status.Fail(status); else _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { ready?.Dispose(); }
        catch (InvalidOperationException) { ready?.Dispose(); }
        finally { source.Dispose(); }
    }

    private void ApplyDiskWindow(WorkspaceSession session,int index,int row,IReadOnlyDictionary<int,QueryStreamChunk> window,bool syncScroll)
    {
        int previousGroup=ResultPosition.GroupIndex;
        session.Decoded=window;
        _diskIndex.Value=index;_diskChunk.Value=window[index];_result.Value=window[index].Page;
        _rowOffset.Value=Math.Clamp(row,0,Math.Max(0,window[index].Page.RowCount-1));if(syncScroll)_cell.Value=null;
        if(previousGroup!=ResultPosition.GroupIndex)_columnOffset.Value=0;
        SyncResultNavigation(syncScroll);_editorRevision.Value++;
    }

    private void StartDiskPage(int index,int row=0,bool fromScroll=false)
    {
        if(_busy.Value||_active.Value is not {Cache:{ } cache} session||index<0||index>=cache.PageCount)return;
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        InvalidateRequest();var source=new CancellationTokenSource();_request=source;var generation=_generation;
        _busy.Value=true;_fileOperation.Value=true;_scrollReading=fromScroll;
        var existing=session.Decoded;
        _=Task.Run(async()=>
        {
            IReadOnlyDictionary<int,QueryStreamChunk>? window=null;string status="";
            try{window=await DecodeWindowAsync(cache,index,row,existing,source.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){status="已取消读页。";}
            catch{status="磁盘页读取失败；原页保持不变。";}
            try
            {
                dispatcher.Post(()=>
                {
                    if(generation!=_generation||!ReferenceEquals(_active.Value,session)||!ReferenceEquals(session.Cache,cache))return;
                    var pending=_pendingScrollRow;_pendingScrollRow=null;_scrollReading=false;
                    _request=null;_busy.Value=false;_fileOperation.Value=false;
                    // A return to the original viewport supersedes this read. Keep its
                    // existing decoded rows instead of applying a stale disk window.
                    if(pending==DisplayedRowStart)return;
                    if(window is not null)
                    {
                        ApplyDiskWindow(session,index,row,window,!fromScroll);
                        if(!fromScroll)_status.Value=$"结果集 {ResultPosition.GroupIndex+1} / {cache.ResultSets.Groups.Count} · {TotalResultRows:N0} 行 · 第 {LogicalPageNumber} / {LogicalPageCount} 页";
                        if(pending is {} next&&next!=DisplayedRowStart)JumpResultRow(next,true);
                    }
                    else {_status.Value=status;SyncResultScroll();}
                });
            }
            catch(ObjectDisposedException){}
            catch(InvalidOperationException){}
            finally{source.Dispose();}
        });
    }

    private void StartExport(QueryExportFormat format,bool requery=false)
    {
        if (_busy.Value || _active.Value is not { } session) return;
        var cache = requery?null:session.Cache;
        // Export what is on screen by default. A bounded preview can represent a
        // selected statement, a measurement preview, or partial data. It must
        // not implicitly re-execute other SQL from the editor.
        IReadOnlyList<QueryStreamChunk>? preview=null;
        if(cache is null&&!requery&&_result.Value is {} displayed)
            preview=_streamPages.Value.Count>0?_streamPages.Value.ToArray():[new QueryStreamChunk(0,_measurement.Value,[],false,displayed)];
        IReadOnlyList<EditorStatement>? statements=null;
        if(cache is null&&preview is null){statements=PrepareEditorStatements(session,false);if(statements is null)return;}
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        var provider = Root?.Platform.Files;
        if (dispatcher is null || _exportPicker is null && provider?.IsSupported != true)
        { Fail("当前平台不支持本地保存位置选择。"); return; }
        InvalidateRequest();
        var source = new CancellationTokenSource(); _request = source; var generation = _generation;
        _busy.Value = true; _fileOperation.Value = true;
        _status.Value = "请选择导出文件的保存位置…";
        _ = ExportUiAsync(session, cache, _queryDatabase.Value, statements, FullQueryTimeout, format, provider, source, generation, dispatcher,preview:preview);
    }

    private static async IAsyncEnumerable<QueryStreamChunk> PreviewExport(IReadOnlyList<QueryStreamChunk> chunks,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        foreach(var chunk in chunks){token.ThrowIfCancellationRequested();yield return chunk;}
        await Task.CompletedTask;
    }

    private async Task ExportUiAsync(WorkspaceSession session, QueryResultSpool? cache, string db, IReadOnlyList<EditorStatement>? statements, TimeSpan timeout,
        QueryExportFormat format, StorageProvider? provider, CancellationTokenSource source, long generation, IDispatcher dispatcher, SelectionSource? selection=null,IReadOnlyList<QueryStreamChunk>? preview=null,
        Func<CancellationToken,IAsyncEnumerable<QueryStreamChunk>>? metadataSource=null,string? metadataTitle=null)
    {
        string status;
        bool failed = false;
        try
        {
            string? path;
            if (_exportPicker is not null) path = await _exportPicker(format, source.Token).ConfigureAwait(false);
            else
            {
                string ext = format == QueryExportFormat.Json ? "json" : "csv";
                var options = new FilePickerOptions
                {
                    Title = metadataTitle ?? (selection is not null ? "导出所选行" : preview is not null ? "导出已读取预览（非完整查询）" : cache is null ? "重新查询编辑器全部 SQL 并完整导出" : "导出完整磁盘缓存"),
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
                var result = await Task.Run(() => QueryExport.WriteAsync(metadataSource is not null ? metadataSource(source.Token) : selection is not null ? selection.ReadAsync(false,source.Token) : cache is not null ? cache.ReadAllAsync(source.Token) : preview is not null ? PreviewExport(preview,source.Token) :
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
                status = $"{(metadataTitle is not null?"元数据":selection is not null?"所选行":preview is not null?"预览":"")}导出完成：{result.Pages} 批 / {result.Rows} 行（{Path.GetFileName(path)}）";
            }
        }
        catch (OperationCanceledException) { status = "已取消导出，原文件未被未完成结果替换。"; }
        catch (InvalidDataException) { failed = true; status = metadataTitle is not null?"元数据导出失败：重复页、列变化或超出容量限制，原文件保留。":"导出失败；列结构不一致请使用长表 CSV 或 JSON，原文件保留。"; }
        catch (InfluxClientException ex) { failed = true; status = "查询导出中断（" + ex.Failure + "），原文件保留。"; }
        catch { failed = true; status = "导出失败（容量、路径、文件权限、列结构或连接异常）；未完成文件不替换原文件。"; }
        try
        {
            dispatcher.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_active.Value, session)) return;
                _request = null; _busy.Value = false; _fileOperation.Value = false;
                if (failed) _status.Fail(status); else _status.Value = status;
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        finally { source.Dispose(); }
    }

    private async Task CopyCellAsync()
    {
        var selected = _cell.Value;
        var clipboard = Root?.Platform.Clipboard;
        var dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        if (selected is not { } cell || clipboard?.IsSupported != true || dispatcher is null)
        {
            Fail("请选择单元格；当前平台须支持剪贴板。");
            return;
        }
        var value = cell.Value;
        // Missing has no value to copy, null is explicit NULL, and empty string stays empty.
        if (value.Kind == ResultValueKind.Missing) { _status.Value = "缺失字段没有原始值。"; return; }
        string raw = value.Kind == ResultValueKind.Null ? "NULL" : value.Value ?? "";
        long generation = _generation;
        bool success = false;
        try { success = await clipboard.SetTextAsync(raw).ConfigureAwait(false); }
        catch { }
        try { dispatcher.Post(() => { if (generation == _generation) { if (success) _status.Value = "已复制原始值。"; else _status.Fail("复制失败。"); } }); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private readonly State<int> _treeRevision = new(0);
    private readonly State<double> _leftSplit = new(0.22);
    private readonly State<double> _editorSplit = new(0.43);

    private Node BuildQueryPanel()
    {
        bool busy = _busy.Value||_managementMode.Value;
        var grid = new List<Node>();
        var page = _result.Value;
        if (page is not null)
        {
            var (cs,ce,layout)=VisibleResultColumns(page);
            string lineWidth=$"width:{64+layout.Starts[^1]}px;";
            var styles = Enumerable.Range(cs,ce-cs).ToDictionary(c=>c,c=>$"width:{layout.Starts[c+1]-layout.Starts[c]}px;");
            var header = new List<Node> { new Text("#") { Class = "grid-index" } };
            AddColumnSpacer(header,layout.Starts[cs]);
            for(int c=cs;c<ce;c++)
            {
                int column=c;var headerButton=ActionButton("result-sort-"+c,new ResultValue(ResultValueKind.String,page.Columns[c]).DisplayText(70)+SortMarker(page,c),
                    ()=>SortResult(page,column),!busy);
                headerButton.Class="grid-header";headerButton.Style=styles[c];header.Add(headerButton);
            }
            AddColumnSpacer(header,layout.Starts[^1]-layout.Starts[ce]);
            if(page.Columns.Count>0)grid.Add(new Div{Id="result-grid-header",Class="grid-line column-head",Style=lineWidth,Children=[..header]});
            var visible=VisibleResultRows();
            AddRowSpacer(grid,DisplayedRowStart-LogicalPageStart);
            foreach(var item in visible)
            {
                int rr=item.Row,batch=item.Batch;var raw=item.Page;
                bool marked=IsRowSelected(batch,rr);
                string prefix=batch==CurrentBatch?"":$"p{batch}-";
                var mark=ActionButton("result-row-"+prefix+rr,(marked?"✓ ":"")+item.Number,()=>ToggleResultRow(batch,rr),!busy,marked);
                mark.Class=marked?"grid-index grid-selected":"grid-index";
                var row=new List<Node>{mark};
                AddColumnSpacer(row,layout.Starts[cs]);
                for(int c=cs;c<ce;c++)
                {
                    int cc=c;bool cellSelected=_cell.Value is {} current&&current.Batch==batch&&current.Row==rr&&current.Col==cc;
                    var cell=ActionButton($"result-{prefix}{rr}-{cc}",DisplayResultCell(raw,rr,cc),
                        ()=>_cell.Value=new(batch,rr,cc,raw.GetValue(rr,cc),raw.Columns[cc],item.Number),!busy,cellSelected);
                    cell.Class=cellSelected?"grid-cell grid-selected":"grid-cell";cell.Style=styles[c];row.Add(cell);
                }
                AddColumnSpacer(row,layout.Starts[^1]-layout.Starts[ce]);
                grid.Add(new Div{Class=item.Number%2==1?"grid-line data-row":"grid-line data-row alt-row",Style=lineWidth,Children=[..row]});
            }
            AddRowSpacer(grid,LogicalPageEnd-DisplayedRowStart-visible.Count);
            if (page.RowCount == 0) grid.Add(new Text("无数据") { Class = "note" });
        }
        else grid.Add(new Text("暂无结果") { Class = "empty-result" });

        var details = _cell.Value is { } selected
            ? $"第 {selected.Number} 行 · {selected.Column}：{selected.Value.DisplayText(500)}"
            : "";
        var editor = new Div { Id = "editor-pane", Class = "editor-pane", Children = [
            new Div { Class = "query-context", Children = [
                new Text("InfluxQL") { Class = "pane-title" },
                new Text("数据库"), new TextBoxCtl { Id = "query-db", AriaLabel = "数据库", Text = _queryDatabase.Value,
                    TextChanged = SetQueryDatabase, IsEnabled = !busy && _active.Value?.Profile.Database is null, Style = "width:156px;" },
                new Text("Measurement"), new TextBoxCtl { Id = "query-measurement", AriaLabel = "Measurement（测量）名称", Text = _measurement.Value,
                    TextChanged = SetMeasurement, IsEnabled = !busy, Style = "width:190px;" },
                ActionButton("generate-sql", "生成 SELECT", GenerateSql, !busy),
                ActionButton("preview-query", "预览 200 行", () => StartQuery(QueryAction.Preview), !busy && !string.IsNullOrWhiteSpace(_measurement.Value))
            ] },
            new Div { Class = "work-toolbar", Children = [
                ActionButton("run-current","▶ 执行 (Ctrl+Enter)",()=>StartStreamQuery(true),!busy,true),
                ActionButton("run-sql", "执行全部", StartStreamQuery, !busy),
                Menu("query-more-run", "更多执行", true,
                    MenuAction("preview-stream-all", "快速预览全部（有上限）", StartPreviewQuery, !busy),
                    MenuAction("preview-stream-current", "快速预览当前（有上限）", () => StartPreviewQuery(true), !busy),
                    MenuAction("run-disk", "完整读取全部到磁盘", StartDiskQuery, !busy),
                    MenuAction("run-current-disk", "完整读取选中/当前到磁盘", () => StartDiskQuery(true), !busy),
                    MenuAction("cancel-sql", "取消查询", CancelQuery, _busy.Value && !_mutating.Value && !_managementMode.Value)),
                ActionButton("cancel-query", "停止", CancelQuery, _busy.Value && !_mutating.Value && !_managementMode.Value),
                ..BuildEditorCommands(busy)
            ] },
            BuildSqlEditor(busy)
        ] };
        Node results = _metadataView.Value is {} view ? BuildMetadataResult(view) : new Div { Id = "result-pane", Class = "result-pane", Children = [
            new Div { Class = "pane-heading", Children = [
                new Text("查询结果") { Class = "pane-title" },
                new Text(page is null ? "" : $"{(CurrentResultGroup?.RowCount??page.RowCount):N0} 行 · {page.Columns.Count:N0} 列") { Class = "note" },
                new Text(_resultElapsedMs.Value is {} ms?$"耗时 {(ms<1000?$"{ms} ms":$"{ms/1000.0:F2} s")}":""){Id="query-duration",Class="note"},
                BuildResultExportMenu(busy),
                new Text(page is null || page.RowCount == 0 ? "0 行" : $"行 {ResultPosition.RowOffset+_rowOffset.Value+1:N0}–{DisplayedRowEnd:N0} / {(CurrentResultGroup?.RowCount??page.RowCount):N0}") { Class = "note" },
                ActionButton("copy-cell", "复制单元格", () => _ = CopyCellAsync(), _cell.Value is not null)
            ] },
            BuildStreamPageSelector(),
            BuildResultTools(page,busy),
            new Div{Class="result-scroll-wrap",Children=[
                new Div{Class="result-scroll-body",Children=[
                    new Div { Id = "result-grid", Class = "grid-window result-grid", ScrollController=_resultScroll, OnScroll=OnResultScroll, Children = [..grid] },
                    new DialogScrollbar{TrackId="result-vertical-scrollbar",Controller=_resultScroll}
                ]},
                new DialogScrollbar{TrackId="result-horizontal-scrollbar",Controller=_resultScroll,Horizontal=true}
            ]},
            new Text(details) { Class = "result-detail", Style=details.Length==0?"display:none;":null }
        ] };
        var split = new AwAUI.Controls.GridSplitter { Id = "query-splitter", Class = "query-splitter",
            Orientation = AwAUI.Controls.Primitives.Orientation.Vertical, SplitPosition = _editorSplit.Value, SplitPositionChanged=v=>_editorSplit.Value=Math.Clamp(v,0.15,0.78),
            SplitterSize = 6, MinSize = 145, SplitterAriaLabel = "调整查询编辑器和结果集高度",
            Style = "flex:1;min-width:0;min-height:0;", Children = [editor, results] };
        return new Div{Class="query-document-host",Children=[BuildQueryTabs(),split]};
    }

    private Node BuildResultExportMenu(bool busy)
    {
        bool cache=_active.Value?.Cache is not null, preview=!cache&&_result.Value is not null;
        var label=cache?"完整导出（缓存）":preview?"导出当前预览":"直接查询并导出";
        var options=new List<Node>{
            MenuAction("export-json","JSON",()=>StartExport(QueryExportFormat.Json),!busy),
            MenuAction("export-csv","CSV 长表",()=>StartExport(QueryExportFormat.Csv),!busy),
            MenuAction("export-wide","CSV 宽表",()=>StartExport(QueryExportFormat.CsvWide),!busy)
        };
        if(preview)
        {
            options.Add(MenuAction("export-requery-json","重查全部编辑器 SQL 并导出 JSON",()=>StartExport(QueryExportFormat.Json,true),!busy));
            options.Add(MenuAction("export-requery-csv","重查全部编辑器 SQL 并导出 CSV 长表",()=>StartExport(QueryExportFormat.Csv,true),!busy));
            options.Add(MenuAction("export-requery-wide","重查全部编辑器 SQL 并导出 CSV 宽表",()=>StartExport(QueryExportFormat.CsvWide,true),!busy));
        }
        return Menu("result-export-menu",label,true,options.ToArray());
    }

    private IReadOnlyList<QueryStreamChunk>? _indexedPreview;
    private ResultSetIndex? _previewSetIndex;
    private readonly State<string> _groupJump=new("1");
    private ResultSetIndex? CurrentResultIndex
    {
        get
        {
            if(_active.Value?.Cache is {} cache)return cache.ResultSets;
            var pages=_streamPages.Value;
            if(pages.Count==0)return null;
            if(!ReferenceEquals(_indexedPreview,pages)){_indexedPreview=pages;_previewSetIndex=ResultSetIndex.From(pages);}
            return _previewSetIndex;
        }
    }
    private ResultSetPage ResultPosition=>CurrentResultIndex is {} index&&CurrentBatch<index.PageCount?index.Page(CurrentBatch):default;
    private ResultSetGroup? CurrentResultGroup=>CurrentResultIndex is {} index&&index.Groups.Count>0?index.Groups[ResultPosition.GroupIndex]:null;
    private long TotalResultRows=>CurrentResultGroup?.RowCount??_result.Value?.RowCount??0;
    private long DisplayedRowStart=>ResultPosition.RowOffset+_rowOffset.Value;
    private long LogicalPageNumber=>DisplayedRowStart/_resultPageSize.Value+1;
    private long LogicalPageCount=>Math.Max(1,(TotalResultRows+_resultPageSize.Value-1)/_resultPageSize.Value);
    private long LogicalPageStart=>(LogicalPageNumber-1)*_resultPageSize.Value;
    private long LogicalPageEnd=>Math.Min(TotalResultRows,LogicalPageStart+_resultPageSize.Value);
    private long DisplayedRowEnd=>_result.Value is not null?DisplayedRowStart+VisibleResultRows().Count:0;
    private void SyncResultNavigation(bool syncScroll=true)
    {
        _groupJump.Value=(ResultPosition.GroupIndex+1).ToString();
        _diskJump.Value=LogicalPageNumber.ToString();
        _resultRowJump.Value=(DisplayedRowStart+1).ToString();
        if(syncScroll)SyncResultScroll();
    }
    private void ClearChunkSort()
    {
        if(_active.Value is not {} s)return;
        s.SortPage=null;s.SortOrder=null;_editorRevision.Value++;
    }
    private void ChangeResultPageSize(int size)
    {
        if(_busy.Value||!ResultPageSizes.Contains(size))return;
        if(_resultPageSize.Value==size)return;
        _resultPageSize.Value=size;
        ClearChunkSort();_cell.Value=null;SyncResultNavigation();
    }
    private void JumpResultRow(long row,bool fromScroll=false)
    {
        if(_busy.Value||_result.Value is null||row<0||row>=TotalResultRows)return;
        long oldPage=LogicalPageNumber;
        var target=CurrentResultGroup is {} group?group.LocateRow(row):(CurrentBatch,checked((int)row));
        if(target.Item1!=CurrentBatch||oldPage!=row/_resultPageSize.Value+1)ClearChunkSort();
        if(_active.Value is {Cache:not null} session)
        {
            if(HasDecodedWindow(session,row))
            {
                ApplyDiskWindow(session,target.Item1,target.Item2,session.Decoded,!fromScroll);
                if(!fromScroll)_status.Value=$"结果集 {ResultPosition.GroupIndex+1} / {session.Cache!.ResultSets.Groups.Count} · {TotalResultRows:N0} 行 · 第 {LogicalPageNumber} / {LogicalPageCount} 页";
            }
            else StartDiskPage(target.Item1,target.Item2,fromScroll);
        }
        else if(target.Item1==CurrentBatch)
        {
            _rowOffset.Value=target.Item2;if(!fromScroll)_cell.Value=null;SyncResultNavigation(!fromScroll);
        }
        else SelectStreamPage(target.Item1,target.Item2,!fromScroll);
    }
    private void JumpResultPage(long page)
    {
        if(page<1||page>LogicalPageCount)return;
        JumpResultRow((page-1)*_resultPageSize.Value);
    }
    private void JumpResultSet(int group)
    {
        if(_busy.Value||CurrentResultIndex is not {} index||(uint)group>=(uint)index.Groups.Count)return;
        var target=index.Groups[group];
        int first=target.RowCount>0?target.LocateRow(0).PhysicalIndex:target.Pages[0];
        ClearChunkSort();
        if(_active.Value?.Cache is not null)StartDiskPage(first);
        else SelectStreamPage(first);
    }
    private Node BuildStreamPageSelector()
    {
        if(_result.Value is null)return new Div{Style="display:none;"};
        var index=CurrentResultIndex;var group=CurrentResultGroup;var pos=ResultPosition;bool idle=!_busy.Value;
        var items=new List<Node>();
        if(index is not null&&group is not null)
        {
            if(index.Groups.Count>1)
            {
                items.Add(ActionButton("result-set-prev","‹ 结果集",()=>JumpResultSet(pos.GroupIndex-1),idle&&pos.GroupIndex>0));
                items.Add(new Text($"结果集 {pos.GroupIndex+1:N0}/{index.Groups.Count:N0}"){Class="note"});
                items.Add(ActionButton("result-set-next","结果集 ›",()=>JumpResultSet(pos.GroupIndex+1),idle&&pos.GroupIndex+1<index.Groups.Count));
                items.Add(new TextBoxCtl{Id="result-set-jump",Text=_groupJump.Value,TextChanged=v=>_groupJump.Value=v,IsEnabled=idle,Style="width:65px;"});
                items.Add(ActionButton("result-set-go","跳转",()=>{if(int.TryParse(_groupJump.Value,out int n))JumpResultSet(n-1);},idle));
            }
            items.Add(new Text($"语句 {group.StatementId+1} · {group.Name}"+(group.Tags.Length>0?$" [{group.Tags}]":"")){Id="result-set-label",Class="note"});
        }
        items.Add(Menu("result-page-size",$"每页 {_resultPageSize.Value:N0} 条",idle,ResultPageSizes.Select(n=>(Node)MenuAction("page-size-"+n,$"{n:N0} 条",()=>ChangeResultPageSize(n))).ToArray()));
        items.Add(ActionButton("disk-prev","‹ 上一页",()=>JumpResultPage(LogicalPageNumber-1),idle&&LogicalPageNumber>1));
        items.Add(new Text($"第 {LogicalPageNumber:N0} / {LogicalPageCount:N0} 页"){Id="logical-page-number",Class="note"});
        items.Add(ActionButton("disk-next","下一页 ›",()=>JumpResultPage(LogicalPageNumber+1),idle&&LogicalPageNumber<LogicalPageCount));
        if(LogicalPageCount>1)
        {
            items.Add(new TextBoxCtl{Id="disk-jump",AriaLabel="跳转页码",Text=_diskJump.Value,TextChanged=v=>_diskJump.Value=v,IsEnabled=idle,Style="width:60px;"});
            items.Add(ActionButton("disk-go","跳页",()=>{if(long.TryParse(_diskJump.Value,out long n))JumpResultPage(n);},idle));
        }
        if(TotalResultRows>RowWindow||(group?.Pages.Count??0)>1)
        {
            items.Add(new TextBoxCtl{Id="result-row-jump",AriaLabel="跳转结果行号",Text=_resultRowJump.Value,TextChanged=v=>_resultRowJump.Value=v,IsEnabled=idle,Style="width:84px;"});
            items.Add(ActionButton("result-row-go","跳转行",()=>{if(long.TryParse(_resultRowJump.Value,out long n)&&n>0)JumpResultRow(n-1);},idle));
        }
        return new Div{Id="logical-result-navigation",Class="work-toolbar",Children=[..items]};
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

    private static ButtonCtl TreeRow(string id, string label, Action action, int level, bool enabled = true, bool selected = false)
    {
        var button = ActionButton(id, label, action, enabled, selected);
        button.Class = selected ? "tree-row tree-selected" : "tree-row";
        button.Style = $"padding-left:{6 + 16 * level}px;";
        string icon=id.StartsWith("session-",StringComparison.Ordinal)?"server":id.StartsWith("db-",StringComparison.Ordinal)?"database":
            (id.StartsWith("measurement-",StringComparison.Ordinal)||id.StartsWith("branch-measurement-",StringComparison.Ordinal))?"measurement":"folder";
        string marker=(id.StartsWith("measurement-",StringComparison.Ordinal)||id.StartsWith("branch-measurement-",StringComparison.Ordinal))?" ":label.StartsWith("▾",StringComparison.Ordinal)?"▾":label.StartsWith("▸",StringComparison.Ordinal)?"▸":" ";
        string title=marker!=" "&&label.Length>=3?label[3..]:label;
        if(id.StartsWith("db-",StringComparison.Ordinal)&&title.StartsWith("数据库 · ",StringComparison.Ordinal))title=title["数据库 · ".Length..];
        button.Children=[new Text(marker){Class="tree-disclosure"},WorkbenchGlyph(icon),new Text(title){Class="tree-node-label"}];
        return button;
    }
    private static Node TreeText(string label, int level) =>
        new Text(label) { Class = "tree-leaf", Style = $"padding-left:{12 + 15 * level}px;" };

    private Node BuildObjectTree()
    {
        bool busy = _busy.Value||_managementMode.Value;
        var items=new List<Node>();
        bool Matches(string value)=>string.IsNullOrEmpty(_treeFilter.Value)||value.Contains(_treeFilter.Value,StringComparison.OrdinalIgnoreCase);
        string selectedDb=_queryDatabase.Value;
        var session=_active.Value!;
        bool DbMatches(string db)=>Matches(db)||GetBranch(session,db) is {Expanded:true,Loaded:true} branch&&branch.Names.Any(Matches);
        // Keep the selected and matching expanded branches visible even when
        // clearing a filter on a server with more than 200 databases.
        var pinned=_databases.Value.Where(db=>GetBranch(session,db)?.Expanded==true&&DbMatches(db)).ToList();
        if(!string.IsNullOrEmpty(selectedDb)&&!pinned.Contains(selectedDb))pinned.Add(selectedDb);
        var all=_databases.Value.Where(DbMatches).Take(201).ToList();
        // Preserve row order for normal-sized directories. Only promote branches
        // outside the visible cap; do it as one batch so multiple pins survive.
        if(pinned.Any(db=>!all.Take(200).Contains(db)))
            all=pinned.Concat(all).Distinct(StringComparer.Ordinal).Take(201).ToList();
        if(all.Count>200)items.Add(TreeText("显示前 200 项，可筛选其他库",1));
        if(all.Count==0)items.Add(TreeText("未加载数据库",1));
        foreach(var db in all.Take(200))
        {
            bool chosen=db==selectedDb;
            var branch=GetBranch(session,db);
            var target=new ObjectTarget(session,db);
            bool selected=Equals(_treeSelection.Value,target);
            string title=new ResultValue(ResultValueKind.String,db).DisplayText(60)+(!_databases.Value.Contains(db)?"（未验证）":"");
            var disclose=ActionButton("tree-disclose-"+db,branch?.Expanded==true?"▾":"▸",()=>ToggleTreeBranch(session,db),!busy);
            disclose.Class="tree-db-disclose";disclose.AriaLabel=(branch?.Expanded==true?"收起 ":"展开 ")+db;
            var row=TreeRow("db-"+db,title,()=>SelectDatabaseNode(target),0,!busy,selected);
            row.Style="padding-left:2px;";
            row.Children=[WorkbenchGlyph("database"),new Text(title){Class="tree-node-label"}];
            items.Add(new Div{Class="tree-db-line",Children=[disclose,new Div{Class="tree-db-title",Children=[ContextTreeRow(row,target)]}]});
            if(branch?.Expanded!=true)continue;
            if(!branch.Loaded)items.Add(TreeText(busy?"正在加载或等待测量…":"未加载测量，刷新重试",2));
            else if(branch.Names.Count==0)items.Add(TreeText("无测量",2));
            if(branch.Offset>0||branch.Names.Count==200)
            {
                items.Add(new Div{Class="tree-pager",Children=[
                    TreePageButton("tree-prev-"+db,"‹","上一页测量："+db,()=>LoadTreeBranch(session,db,branch.Offset-200),!busy&&branch.Offset>0),
                    new Text($"第 {branch.Offset/200+1} 页 · {branch.Names.Count} 项"){Class="note"},
                    TreePageButton("tree-next-"+db,"›","下一页测量："+db,()=>LoadTreeBranch(session,db,branch.Offset+200),!busy&&branch.Loaded&&branch.Names.Count==200&&branch.Offset<1_000_000)
                ]});
            }
            var visible=branch.Names.Where(x=>Matches(x)||Matches(db)).ToList();
            if(chosen&&!string.IsNullOrEmpty(_measurement.Value)&&Matches(_measurement.Value)&&!visible.Contains(_measurement.Value))visible.Insert(0,_measurement.Value);
            foreach(var x in visible)
            {
                var m=new ObjectTarget(session,db,x);
                string name=new ResultValue(ResultValueKind.String,x).DisplayText(80);
                // Other branches do not share current-query ids.
                items.Add(ContextTreeRow(TreeRow(chosen?"measurement-"+x:BranchMeasurementId(db,x),name,()=>{if(BindObjectTarget(m))SelectTreeTarget(m);},2,!busy,Equals(_treeSelection.Value,m)),m));
            }
        }
        return new Div{Class="tree-branch",Children=[..items]};
    }

    protected override string? GlobalStyleSheet => """
        .page { width:100%; height:100%; display:flex; flex-direction:column; background-color:var(--aw-bg); color:var(--aw-text); font-size:13px; }
        .menu-bar { display:flex; flex-direction:row; align-items:center; padding:2px 8px; gap:2px; flex-shrink:0; background-color:var(--aw-surface); border-bottom:1px solid var(--aw-border); }
        .menu-bar .aw-drop-down-button-trigger { background-color:transparent; border-color:transparent; border-radius:3px; min-height:29px; padding:4px 10px; }
        .main-menu-item { justify-content:flex-start; align-items:center; text-align:left; }
        .main-menu-label { display:flex; flex-direction:row; justify-content:flex-start; align-items:center; flex:1; text-align:left; }
        .menu-bar .aw-drop-down-button-trigger > [part="indicator"] { display:none; }
        .menu-bar .aw-drop-down-button-trigger:hover { background-color:var(--aw-bg); border-color:var(--aw-border); }
        .workbench-toolbar { display:flex; flex-direction:row; align-items:center; gap:6px; flex-shrink:0; padding:5px 8px; border-bottom:1px solid var(--aw-border); }
        .brand { font-size:15px; font-weight:600; margin-right:12px; }
        .note { color:var(--aw-text-muted); font-size:12px; }
        :root[data-aw-fluent] .aw-textbox:focus-within { outline:0px solid transparent; outline-width:0px; outline-style:none; outline-offset:0px; border-color:var(--aw-accent); border-bottom-color:var(--aw-accent); background-color:var(--aw-control); }
        :root[data-aw-fluent] .aw-textbox[data-invalid="true"]:focus-within { border-color:var(--aw-danger); border-bottom-color:var(--aw-danger); }
        :root[data-aw-fluent] .editor-input:focus { outline:0px solid transparent; outline-width:0px; outline-style:none; border-color:var(--aw-accent); }
        .workspace { flex:1; min-height:0; min-width:0; display:flex; }
        .side { height:100%; min-height:0; min-width:0; display:flex; flex-direction:column; background-color:var(--aw-surface); border-right:1px solid var(--aw-border); }
        .side-heading { background-color:var(--aw-bg); flex-shrink:0; display:flex; align-items:center; justify-content:space-between; padding:9px 10px; border-bottom:1px solid var(--aw-border); font-size:14px; font-weight:600; }
        .tree-filter { padding:6px 8px; flex-shrink:0; display:flex; flex-direction:row; gap:4px; align-items:center; }
        .database-list.measurement-search-list { max-height:none; }
        .measurement-search-row { width:100%; min-width:0; text-align:left; justify-content:flex-start; flex-shrink:0; }
        .tree-scroll { flex:1; min-height:0; overflow-y:auto; overflow-x:auto; display:flex; flex-direction:column; gap:0; padding:4px; }
        .tree-db-line { display:flex;flex-direction:row;align-items:center;min-width:0;flex-shrink:0;padding-left:16px; }
        .tree-db-title { flex:1;min-width:0; }
        .tree-db-disclose { width:22px;min-width:22px;min-height:24px;padding:0;border-color:transparent;background-color:transparent; }
        .tree-branch { display:flex; flex-direction:column; min-width:0; flex-shrink:0; gap:0; }
        .tree-row { width:100%; min-height:27px; flex-shrink:0; justify-content:flex-start; text-align:left; border:1px solid transparent; background-color:transparent; color:var(--aw-text); border-radius:3px; overflow:hidden; font-size:13px; }
        .tree-row:hover { background-color:var(--aw-bg); border-color:var(--aw-border); }
        .tree-selected { font-weight:600; background-color:var(--aw-control-hover); color:var(--aw-accent); border-left:3px solid var(--aw-accent); }
        .tree-row.tree-selected:hover { background-color:var(--aw-control-pressed); border-color:var(--aw-accent); border-left:3px solid var(--aw-accent); color:var(--aw-accent); }
        .tree-leaf { flex-shrink:0; min-height:23px; color:var(--aw-text-muted); font-size:12px; overflow:hidden; }
        .tree-pager { display:flex; flex-direction:row; align-items:center; gap:6px; padding-left:40px; flex-shrink:0; }
        .tree-group { color:var(--aw-text-muted); padding:8px 8px 4px; font-weight:600; font-size:12px; flex-shrink:0; }
        .side-actions { flex-shrink:0; padding:6px; border-top:1px solid var(--aw-border); display:flex; gap:4px; flex-wrap:wrap; }
        .scroll { flex:1; min-height:0; overflow-y:auto; display:flex; flex-direction:column; gap:6px; }
        .panel { flex:1; min-width:0; min-height:0; height:100%; padding:16px; display:flex; flex-direction:column; gap:10px; background-color:var(--aw-surface); overflow-y:auto; }
        .panel > * { flex-shrink:0; }
        .account-list { display:flex; flex-direction:column; gap:3px; max-height:220px; min-height:34px; overflow-y:auto; border:1px solid var(--aw-border); padding:4px; }
        .account-list > * { flex-shrink:0; }
        .section { font-size:17px; font-weight:600; }
        .row { display:flex; gap:8px; flex-wrap:wrap; align-items:center; }
        .field { display:flex; flex-direction:column; gap:4px; }
        .input { width:100%; }
        .status { padding:10px; border:1px solid var(--aw-border); border-radius:4px; }
        .entry { flex-shrink:0; width:100%; }
        .query-document-host { width:100%;height:100%;min-height:0;min-width:0;display:flex;flex-direction:column; }
        .query-tabs { display:flex;flex-direction:row;align-items:center;gap:3px;padding:2px 5px;border-bottom:1px solid var(--aw-border);background-color:var(--aw-bg);overflow-x:auto;overflow-y:hidden;flex-shrink:0;height:32px; }
        .query-tab { display:flex;flex-direction:row;align-items:center;flex-shrink:0;border:1px solid var(--aw-border);border-radius:4px; }
        .query-tab.active { background-color:var(--aw-surface); border-top:2px solid var(--aw-accent); }
        .query-tab.active .aw-button { color:var(--aw-text); }
        .query-tab.active .aw-button:first-child { font-weight:600; }
        .query-tab .aw-button,.query-tabs > .aw-button { min-height:24px;padding:2px 7px;font-size:12px;border-radius:3px;border-color:transparent; }
        .query-splitter { width:100%; height:100%; flex:1; min-height:0; min-width:0; background-color:var(--aw-bg); }
        .query-splitter > div { min-height:0; }
        .editor-pane,.result-pane { width:100%; height:100%; min-height:0; min-width:0; display:flex; flex-direction:column; background-color:var(--aw-surface); overflow:hidden; gap:0; }
        .pane-heading { background-color:var(--aw-bg); padding:5px 9px; flex-shrink:0; min-height:34px; display:flex; flex-direction:row; gap:10px; align-items:center; flex-wrap:wrap; border-bottom:1px solid var(--aw-border); }
        .pane-title { font-weight:600; font-size:14px; }
        .query-context,.work-toolbar { padding:4px 8px; flex-shrink:0; display:flex; flex-direction:row; align-items:center; gap:5px; flex-wrap:wrap; }
        .work-toolbar { border-bottom:1px solid var(--aw-border); }
        .work-toolbar .aw-button,.query-context .aw-button,.pane-heading .aw-button,.side-actions .aw-button { min-height:27px; padding:3px 8px; font-size:12px; border-radius:3px; }
        .editor-shell { flex:1; min-height:0; display:flex; flex-direction:column; padding:0 8px 5px; gap:3px; overflow-y:auto; }
        .editor-command { display:flex; flex-direction:row; flex-shrink:0; gap:4px; align-items:center; flex-wrap:wrap; }
        .editor-caption { font-size:11px; color:var(--aw-text-muted); flex-shrink:0; }
        .editor-input { flex:1; min-height:48px; width:100%; background-color:var(--aw-control); color:var(--aw-text); border:1px solid var(--aw-border); border-radius:2px; }
        .editor-extra { flex-shrink:0; max-height:100px; overflow-y:auto; display:flex; flex-direction:column; padding:4px; gap:4px; border:1px solid var(--aw-border); }
        .grid-window { min-height:100px; max-height:360px; overflow-x:auto; overflow-y:auto; border:1px solid var(--aw-border); }
        .result-scroll-wrap { flex:1; min-height:60px; min-width:0; margin:0 8px; display:flex; flex-direction:column; overflow:hidden; }
        .result-scroll-body { flex:1; min-height:0; min-width:0; display:flex; flex-direction:row; }
        .result-grid { flex:1; min-height:0; min-width:0; max-height:none; background-color:var(--aw-surface); }
        .grid-line { display:flex; flex-direction:row; align-items:stretch; gap:0; width:max-content; min-width:100%; flex-shrink:0; }
        .column-head { background-color:var(--aw-bg); }
        .result-grid .column-head { position:sticky; top:0; z-index:2; height:30px; min-height:30px; flex-shrink:0; }
        .result-grid .data-row { height:28px; min-height:28px; max-height:28px; flex-shrink:0; }
        .alt-row { background-color:var(--aw-bg); }
        .grid-index { width:64px; flex-shrink:0; font-size:12px; font-weight:400; padding:4px; border:0; border-radius:0; border-right:1px solid var(--aw-border); border-bottom:1px solid var(--aw-border); background-color:transparent; }
        .grid-header { width:130px; flex-shrink:0; font-weight:600; padding:5px 8px; border-radius:0; border:0; border-right:1px solid var(--aw-border); border-bottom:1px solid var(--aw-border); background-color:transparent; justify-content:flex-start; text-align:left; min-height:30px; }
        .grid-cell { width:130px; flex-shrink:0; font-weight:400; height:28px; min-height:28px; overflow:hidden; border-radius:0; border:0; border-right:1px solid var(--aw-border); border-bottom:1px solid var(--aw-border); background-color:transparent; justify-content:flex-start; text-align:left; padding:3px 8px; }
        .grid-cell:hover,.grid-header:hover { background-color:var(--aw-control-hover); }
        .grid-selected,.grid-selected:hover { background-color:var(--aw-accent); color:var(--aw-accent-text); }
        .empty-result { padding:22px; color:var(--aw-text-muted); font-size:13px; }
        .result-tools { flex-shrink:0; display:flex; flex-direction:column; min-height:0; }
        .result-detail { color:var(--aw-text-muted); font-size:12px; padding:5px 8px; flex-shrink:0; max-height:32px; overflow:hidden; }
        .database-list { min-height:60px; max-height:180px; overflow-y:auto; display:flex; flex-direction:column; gap:4px; padding:8px; border:1px solid var(--aw-border); border-radius:4px; }
        .status-bar { display:flex; flex-direction:row; min-height:26px; flex-shrink:0; align-items:center; gap:12px; padding:4px 9px; border-top:1px solid var(--aw-border); background-color:var(--aw-bg); }
        .status-message { flex:1; min-width:0; font-size:12px; overflow:hidden; white-space:nowrap; text-overflow:ellipsis; }
        .status-indicator { flex-shrink:0; font-size:12px; }
        .status-ok { color:var(--aw-success); }
        .status-busy { color:var(--aw-accent); }
        .status-error { color:var(--aw-danger); }
        .status.status-error { color:var(--aw-danger); border-color:var(--aw-danger); }
        .dialog-status.status-error { color:var(--aw-danger); }
        .app-dialog-overlay { position:fixed; inset:0; pointer-events:none; background-color:#0006; }
        .app-dialog-frame { position:fixed; display:flex; flex-direction:column; align-items:stretch; gap:0; padding:0; min-width:0; min-height:0; border:1px solid var(--aw-border); border-radius:6px; background-color:var(--aw-surface); color:var(--aw-text); overflow:hidden; }
        .app-dialog-header { background-color:var(--aw-bg); display:flex; flex-direction:row; align-items:center; min-height:40px; padding:6px 14px; gap:8px; flex-shrink:0; border-bottom:1px solid var(--aw-border); }
        .app-dialog-title { font-size:16px; font-weight:600; flex:1; min-width:0; overflow-wrap:anywhere; }
        .dialog-size-button { width:30px; height:26px; min-height:26px; padding:2px; flex-shrink:0; }
        .dialog-size-glyph { flex-shrink:0; pointer-events:none; }
        .dialog-size-button,.dialog-close-button { border-color:transparent; background-color:transparent; }
        .dialog-close-button:hover { color:var(--aw-danger); background-color:var(--aw-control-hover); }
        .dialog-close-button { width:30px; height:26px; min-height:26px; padding:2px; font-size:18px; flex-shrink:0; }
        .app-dialog-main { display:flex; flex-direction:column; flex:1; min-height:0; min-width:0; margin-right:6px; margin-bottom:6px; overflow:hidden; }
        .app-dialog-main text { min-width:0; max-width:100%; white-space:normal; overflow-wrap:anywhere; }
        .app-dialog-main .aw-button { min-width:0; max-width:100%; overflow:hidden; }
        .app-dialog-main .row,.app-dialog-main .field,.app-dialog-main .status,.app-dialog-main .account-list,.app-dialog-main .database-list { min-width:0; max-width:100%; }
        .app-dialog-main .account-list,.app-dialog-main .database-list { overflow-x:hidden; }
        .dialog-resize-grip { position:absolute; z-index:9; touch-action:none; }
        .dialog-resize-right { top:42px; bottom:20px; right:0; width:5px; cursor:ew-resize; }
        .dialog-resize-bottom { left:0; right:20px; bottom:0; height:5px; cursor:ns-resize; }
        .dialog-resize-corner { bottom:0; right:0; width:19px; height:19px; cursor:nwse-resize; display:flex; align-items:flex-end; justify-content:center; }
        .dialog-resize-symbol { font-size:14px; color:var(--aw-text-muted); pointer-events:none; }
        .management-dialog-body { display:flex; flex-direction:column; flex:1; min-width:0; min-height:0; overflow:hidden; }
        .management-dialog-body .dialog-scroll-host > .panel { height:auto; flex:1; min-width:0; min-height:0; padding-right:20px; overflow-x:hidden; overflow-y:auto; }
        .management-footer { flex-shrink:0; display:flex; flex-direction:row; align-items:center; gap:8px; padding:8px 26px 8px 16px; border-top:1px solid var(--aw-border); background-color:var(--aw-surface); }
        .management-footer-status { flex:1; min-width:0; overflow:hidden; }
        .connection-dialog-body { display:flex; flex-direction:column; flex:1; gap:10px; padding:12px 22px 14px 16px; min-width:0; min-height:0; overflow:hidden; }
        .dialog-scroll-host > .connection-form,.delete-dialog-scroll { flex:1; min-width:0; min-height:0; overflow-x:hidden; overflow-y:auto; display:flex; flex-direction:column; gap:9px; }
        .connection-form > *,.delete-dialog-scroll > * { flex-shrink:0; }
        .connection-dialog-body > .dialog-toolbar,.connection-dialog-body > .dialog-footer,.connection-dialog-body > text { flex-shrink:0; }
        .dialog-scroll-host { display:flex; flex-direction:row; flex:1; min-height:0; min-width:0; overflow:hidden; }
        .dialog-scroll-host > .panel,.dialog-scroll-host > .connection-form,.dialog-scroll-host > .connection-table,.dialog-scroll-host > .delete-dialog-scroll { flex:1; min-width:0; min-height:0; }
        .series-filter-pair { display:flex; flex-direction:row; gap:10px; min-width:0; }
        .series-filter-pair > .field { flex:1; min-width:0; }
        .metadata-directory-split { display:flex; flex-direction:row; gap:8px; flex:1; min-height:0; margin:0 8px; }
        .metadata-directory-keys { flex:0 0 32%; min-width:100px; min-height:0; display:flex; flex-direction:column; }
        .metadata-directory-values { flex:1; min-width:0; min-height:0; display:flex; flex-direction:column; }
        .metadata-directory-list { flex:1; min-height:0; min-width:0; display:flex; flex-direction:column; overflow-y:auto; overflow-x:hidden; border:1px solid var(--aw-border); }
        .metadata-directory-row { height:28px; min-height:28px; max-height:28px; flex-shrink:0; overflow:hidden; display:flex; flex-direction:row; align-items:center; }
        .metadata-directory-cell { flex:1; min-width:0; width:auto; height:28px; min-height:28px; justify-content:flex-start; text-align:left; overflow:hidden; white-space:nowrap; }
        .series-virtual-list { flex:1; min-height:0; min-width:0; overflow-x:hidden; overflow-y:auto; display:flex; flex-direction:column; border:1px solid var(--aw-border); }
        .series-virtual-row { height:28px; min-height:28px; max-height:28px; width:100%; flex-shrink:0; overflow:hidden; display:flex; flex-direction:row; align-items:center; justify-content:flex-start; text-align:left; padding:2px 8px; border-bottom:1px solid var(--aw-border); }
        .app-dialog-main .series-virtual-row text { white-space:nowrap; overflow:hidden; }
        .dialog-scroll-host > .account-list,.dialog-scroll-host > .database-list,.dialog-scroll-host > .connection-preview { flex:1; min-width:0; min-height:0; overflow-x:hidden; overflow-y:auto; }
        .dialog-scroll-fill > .account-list,.dialog-scroll-fill > .database-list,.dialog-scroll-fill > .connection-preview { max-height:none; }
        .server-report-list { flex:1; min-height:0; min-width:0; overflow-y:auto; overflow-x:hidden; display:flex; flex-direction:column; border:1px solid var(--aw-border); }
        .server-report-list > * { flex-shrink:0; }
        .report-property { display:flex; flex-direction:row; min-width:0; padding:7px 10px; gap:12px; border-bottom:1px solid var(--aw-border); align-items:flex-start; }
        .report-property-key { flex:0 0 34%; min-width:0; font-weight:600; color:var(--aw-text-muted); overflow-wrap:anywhere; }
        .app-dialog-main .report-property-value { flex:1; min-width:0; white-space:pre-wrap; overflow-wrap:anywhere; }
        .app-dialog-main .report-json { padding:8px 10px; white-space:pre-wrap; overflow-wrap:anywhere; font-family:Consolas,monospace; }

        .delete-dialog-scroll .delete-target { max-height:none; overflow:visible; }
        .dialog-scroll-rail { width:12px; flex-shrink:0; align-self:stretch; position:relative; touch-action:none; }
        .dialog-scroll-rail.scroll-active { background-color:var(--aw-bg); border-radius:4px; cursor:default; }
        .dialog-scroll-thumb { position:absolute; left:2px; right:2px; border-radius:4px; background-color:var(--aw-text-muted); pointer-events:none; }
        .result-horizontal-rail { height:12px; flex-shrink:0; position:relative; touch-action:none; margin-right:12px; background-color:var(--aw-bg); border-radius:4px; }
        .result-horizontal-rail .dialog-scroll-thumb { left:auto; right:auto; top:2px; bottom:2px; }
        .result-horizontal-rail:hover .dialog-scroll-thumb,.dialog-scroll-rail:hover .dialog-scroll-thumb { background-color:var(--aw-text); }
        .rp-policy-row { width:100%; min-width:0; padding:8px 10px; justify-content:flex-start; text-align:left; }
        .rp-policy-content { width:100%; min-width:0; display:flex; flex-direction:column; align-items:stretch; gap:4px; }
        .rp-policy-name { font-weight:600; min-width:0; }
        .rp-policy-properties { display:flex; flex-direction:row; flex-wrap:wrap; gap:4px 12px; min-width:0; }
        .rp-policy-property { font-size:12px; max-width:100%; overflow-wrap:anywhere; }
        .dialog-toolbar,.dialog-footer { display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; gap:6px; }
        .dialog-footer { padding-top:10px; padding-right:4px; border-top:1px solid var(--aw-border); }
        .dialog-spacer { flex:1; min-width:0; }
        .connection-table { flex:1; min-height:0; min-width:0; overflow-x:hidden; overflow-y:auto; border:1px solid var(--aw-border); display:flex; flex-direction:column; }
        .connection-table-head,.connection-table-row { display:flex; flex-direction:row; align-items:center; gap:8px; padding:6px 9px; width:100%; min-width:0; min-height:29px; border-radius:0; }
        .connection-table-head { flex-shrink:0; font-size:12px; font-weight:600; background-color:var(--aw-bg); border-bottom:1px solid var(--aw-border); }
        .connection-table-row { background-color:transparent; color:var(--aw-text); text-align:left; justify-content:flex-start; border:0; border-bottom:1px solid var(--aw-border); font-size:13px; font-weight:400; }
        .connection-table-row:hover { background-color:var(--aw-control-hover); }
        .connection-row-selected,.connection-row-selected:hover { background-color:var(--aw-accent); color:var(--aw-accent-text); }
        .connection-name-col { width:32%; min-width:0; overflow:hidden; flex-shrink:0; }
        .connection-name-cell { display:flex; gap:5px; flex-direction:row; align-items:center; }
        .connection-address-col { flex:1; min-width:0; overflow:hidden; }
        .connection-db-col { width:21%; min-width:0; overflow:hidden; flex-shrink:0; }
        .connection-table-item { flex-shrink:0; }
        .connection-empty { min-height:140px; display:flex; flex-direction:column; align-items:center; justify-content:center; gap:8px; color:var(--aw-text-muted); }
        .connection-form { display:flex; flex-direction:column; gap:9px; min-width:0; }
        .connection-form-row { display:flex; flex-direction:row; align-items:center; gap:12px; min-width:0; }
        .connection-form-label { width:88px; flex-shrink:0; color:var(--aw-text); font-size:13px; }
        .connection-form-input { flex:1; min-width:0; }
        .connection-form-row > .row,.endpoint-row,.endpoint-help { flex:1; min-width:0; display:flex; flex-direction:row; align-items:center; gap:7px; flex-wrap:wrap; }
        .endpoint-row > .connection-form-input { flex:1; min-width:92px; }
        .connection-help { padding-left:100px; font-size:12px; color:var(--aw-text-muted); }
        .dialog-status { padding:8px 10px; background-color:var(--aw-bg); border-radius:3px; font-size:12px; min-height:26px; color:var(--aw-text); }
        .connection-preview { max-height:65px; overflow-y:auto; border:1px solid var(--aw-border); padding:5px 8px; display:flex; flex-direction:column; gap:3px; }
        .about-brand { display:flex; flex-direction:row; gap:12px; align-items:center; color:var(--aw-accent); }
        .about-identity { display:flex; flex-direction:column; gap:2px; }
        .about-name { color:var(--aw-text); font-size:20px; font-weight:600; }
        .about-version { font-size:13px; color:var(--aw-text-muted); }
        .about-facts { display:flex; flex-direction:column; gap:0; border:1px solid var(--aw-border); border-radius:5px; }
        .about-fact { display:flex; flex-direction:row; gap:12px; align-items:center; padding:8px 10px; border-bottom:1px solid var(--aw-border); }
        .about-fact > text:first-child { width:75px; flex-shrink:0; }
        .settings-section { font-weight:600; font-size:14px; padding:7px 0 4px; border-bottom:1px solid var(--aw-border); }
        .settings-pair { display:flex; flex-direction:row; gap:12px; flex-wrap:wrap; }
        .settings-pair > .field { flex:1 1 180px; min-width:0; }
        .workspace-empty { height:100%; display:flex; flex-direction:column; align-items:center; justify-content:center; gap:10px; background-color:var(--aw-surface); color:var(--aw-text-muted); }
        .workspace-empty-hint { max-width:440px; font-size:12px; text-align:center; line-height:1.6; }
        .icon-action { display:flex; flex-direction:row; align-items:center; gap:5px; padding:3px 8px; font-size:12px; min-height:28px; }
        .icon-action .workbench-glyph { flex-shrink:0; }
        .tree-context-target { flex-shrink:0; width:100%; min-width:0; }
        .object-menu-header { display:flex; flex-direction:row; align-items:center; gap:9px; font-size:13px; min-width:150px; }
        .object-menu-danger { color:var(--aw-danger); }
        .object-menu-item,.object-menu-danger { min-height:29px; }
        .metadata-cell { white-space:nowrap; overflow:hidden; padding:5px 8px; }
        .toolbar-icon { width:32px; min-width:32px; height:29px; min-height:29px; padding:3px; border-color:transparent; background-color:transparent; border-radius:3px; justify-content:center; align-items:center; }
        .toolbar-run-icon:not(:disabled) { color:var(--aw-accent); }
        .toolbar-stop-icon:not(:disabled) { color:var(--aw-danger); }
        .toolbar-icon:hover { border-color:var(--aw-border); background-color:var(--aw-control-hover); }
        .toolbar-icon:active:not(:disabled),.icon-action:active:not(:disabled) { background-color:var(--aw-control-pressed); border-color:var(--aw-border); }
        .toolbar-run-icon:hover:not(:disabled) { color:var(--aw-accent-text); background-color:var(--aw-accent); border-color:var(--aw-accent); }
        .danger-action { color:var(--aw-danger); }
        .danger-action:hover:not(:disabled) { color:var(--aw-danger); border-color:var(--aw-danger); }
        .toolbar-tip-target { flex-shrink:0; display:flex; }
        .tree-row { gap:5px; min-height:24px; padding-top:2px; padding-bottom:2px; }
        .tree-disclosure { width:11px; flex-shrink:0; text-align:center; font-size:12px; }
        .tree-node-label { flex:1; min-width:0; overflow:hidden; }
        .toolbar-separator { width:1px; min-height:20px; background-color:var(--aw-border); flex-shrink:0; margin:0 2px; }
        .workbench-toolbar { gap:2px; padding:3px 6px; overflow-x:auto; overflow-y:hidden; background-color:var(--aw-surface); }
        .delete-target { padding:10px; display:flex; flex-direction:column; gap:7px; background-color:var(--aw-bg); border:1px solid var(--aw-border); max-height:240px; overflow-y:auto; }
        .delete-warning { color:var(--aw-danger); font-weight:600; padding:8px; }
        .danger-confirm { color:var(--aw-danger); border-color:var(--aw-danger); font-weight:600; }
        .toolbar-context { max-width:260px; overflow:hidden; flex-shrink:1; min-width:0; white-space:nowrap; }
        @media (max-width: 1024px) { .toolbar-context { display:none; } }
        .workbench-toolbar .icon-action,.dialog-toolbar .icon-action { border-color:transparent; background-color:transparent; }
        .workbench-toolbar .icon-action:hover,.dialog-toolbar .icon-action:hover{ border-color:var(--aw-border); background-color:var(--aw-control-hover); }
        """;

    private static ButtonCtl ActionButton(string id, string label, Action action, bool enabled = true, bool accent = false, bool danger = false) =>
        new() { Id = id, IsEnabled = enabled, IsAccent = accent, Class = danger ? "danger-action" : "", OnClick = _ => action(), Children = [new Text(label)] };

    private static Div Field(string label, string id, string value, Action<string> changed, bool enabled, bool password = false) =>
        new() { Class = "field", Children = [
            new Text(label),
            new TextBoxCtl { Id = id, Class = "input", AriaLabel = label, Text = value, TextChanged = changed,
                IsEnabled = enabled, IsPassword = password }
        ] };

    protected override Node Build()
    {
        _=_treeRevision.Value;
        bool busy = _busy.Value||_managementMode.Value;
        var tree = new List<Node>();
        foreach (var session in _sessions.Value)
        {
            bool active = ReferenceEquals(_active.Value, session);
            string label=session.Profile.Name+(_sessions.Value.Count(x=>x.Profile.Name==session.Profile.Name)>1?" · "+session.Id.ToString("N")[..4]:"");
            var target=new ObjectTarget(session);
            tree.Add(ContextTreeRow(TreeRow("session-" + session.Id.ToString("N"), (active && !session.TreeSessionCollapsed ? "▾  " : "▸  ") + label,
                () => {
                    if(ReferenceEquals(_active.Value,session))
                    {
                        if(!busy&&!session.DatabasesLoaded){session.TreeSessionCollapsed=false;StartQuery(QueryAction.Databases);}
                        else{session.TreeSessionCollapsed=!session.TreeSessionCollapsed;_treeRevision.Value++;}
                    }
                    else ActivateSession(session);
                    SelectTreeTarget(target);
                }, 0, !_mutating.Value&&!_managementMode.Value, Equals(_treeSelection.Value,target)),target));
            if (active && !session.TreeSessionCollapsed) tree.Add(BuildObjectTree());
        }
        if (_sessions.Value.Count == 0) tree.Add(TreeText("暂无连接", 0));
        var side = new Div { Id = "object-explorer", Class = "side", Children = [
            new Div { Class = "side-heading", Children = [
                new Text("连接对象")
            ] },
            _queryMode.Value ? new Div { Class = "tree-filter", Children = [new TextBoxCtl { Id="tree-filter", AriaLabel="筛选已显示数据库/测量", Watermark="筛选已显示对象",
                Text=_treeFilter.Value, TextChanged=v=>_treeFilter.Value=v, IsEnabled=!busy, Style="flex:1;min-width:0;" },
                ActionButton("tree-search-measurements","查找",OpenCurrentMeasurementSearch,!busy&&MeasurementSearchCurrentTarget() is{} search&&CanSearchMeasurement(search)) ] } : new Div { Style="display:none;" },
            new Div { Class = "tree-scroll", Children = [..tree] }
        ] };
        Node content = _queryMode.Value ? BuildQueryPanel() :
            new Div{Class="workspace-empty",Children=[
                WorkbenchGlyph("server",42),new Text("没有打开的查询工作台"){Class="section"},
                new Text("选择已保存的连接后连接，或新建连接以浏览数据库、测量与查询。支持 InfluxDB 1.x 与 MiniInflux。"){Class="workspace-empty-hint"},
                new Div{Class="row",Children=[ActionButton("empty-connect","管理连接",ShowConnectionManager,true,true),ActionButton("empty-new","新建连接",New)]}
            ]};
        return new Div { Class = "page", Children = [
            BuildMenuBar(),
            BuildWorkbenchToolbar(),
            new AwAUI.Controls.GridSplitter { Id = "workspace-splitter", Class = "workspace",
                Orientation=AwAUI.Controls.Primitives.Orientation.Horizontal, SplitPosition=_leftSplit.Value, SplitPositionChanged=v=>_leftSplit.Value=Math.Clamp(v,0.18,0.42),
                MinSize=190, SplitterSize=6, SplitterAriaLabel="调整连接对象栏宽度",
                Style="flex:1;min-height:0;min-width:0;", Children=[side, content] },
            new Div { Class = "status-bar", Children = [
                new Text(_busy.Value ? "● 处理中" : _status.Failed.Value ? "● 错误" : "● 就绪") { Id = "status-indicator",
                    Class = "status-indicator " + (_busy.Value ? "status-busy" : _status.Failed.Value ? "status-error" : "status-ok") },
                new Text(_status.Value) { Id = "status-message", Class = "status-message" + (_status.Failed.Value ? " status-error" : "") }
            ] },
            BuildConnectionDialog(),BuildManagementDialog(),BuildDeleteConfirmation(),BuildConfigurationDialog()
        ] };
    }
}
