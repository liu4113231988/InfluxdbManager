using AwAUI;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    private sealed record EditState(string Text,int Start,int End);
    private sealed record HistoryItem(string Database,string Sql,DateTimeOffset At);
    private sealed class EditorSession
    {
        public int Start,End;
        public List<EditState> Undo{get;}=[];
        public List<EditState> Redo{get;}=[];
        public List<HistoryItem> History{get;}=[];
        public void RecordUndo(string text)
        {
            Undo.Add(new(text,Math.Min(Start,text.Length),Math.Min(End,text.Length)));
            Trim(Undo);Redo.Clear();
        }
        public static void Trim(List<EditState> entries){while(entries.Count>48||entries.Sum(x=>(long)x.Text.Length)>512*1024)entries.RemoveAt(0);}
    }
    private readonly State<int> _editorRevision=new(0);
    private readonly State<bool> _suggestionsOpen=new(false),_searchOpen=new(false),_historyOpen=new(false);
    private readonly State<IReadOnlyList<EditorSuggestion>> _editorSuggestions=new(Array.Empty<EditorSuggestion>());
    private readonly State<int> _suggestionIndex=new(0);
    private readonly State<string> _findText=new(""),_replaceText=new("");
    private CancellationTokenSource? _completionRequest;
    private bool _applyingEditor;
    private string? _highlightText;
    private bool _highlightDark;
    private IReadOnlyList<InputHighlightSpan> _highlightCache=[];
    private void CloseEditorTransient()
    {
        _suggestionsOpen.Value=false;_editorSuggestions.Value=[];_searchOpen.Value=false;_historyOpen.Value=false;
        try{_completionRequest?.Cancel();}catch(ObjectDisposedException){} _completionRequest=null;
    }
    private InputElement? EditorInput()
    {
        if(Root is null)return null;
        return Find(Root.RootElement) as InputElement;
        static Element? Find(Element element)
        {
            if(element.Id=="sql-editor")return element;
            foreach(var child in element.Children)if(Find(child) is{} found)return found;
            return null;
        }
    }
    private (int Start,int End) Selection()
    {
        var input=EditorInput();var editor=_active.Value?.Editor;
        int a=input?.SelectionStart??editor?.Start??0,b=input?.SelectionEnd??editor?.End??0;
        return(Math.Clamp(a,0,_sql.Value.Length),Math.Clamp(b,0,_sql.Value.Length));
    }
    private void OnEditorSelection(TextSelectionEvent e)
    {
        if(_active.Value is not{} session)return;
        if(session.Editor.Start==e.SelectionStart&&session.Editor.End==e.SelectionEnd)return;
        session.Editor.Start=e.SelectionStart;session.Editor.End=e.SelectionEnd;_editorRevision.Value++;
        if(_suggestionsOpen.Value)UpdateEditorSuggestions(false);
    }
    private void SetEditorSelection(int start,int end)
    {
        if(_active.Value is not{} s)return;
        start=Math.Clamp(start,0,_sql.Value.Length);end=Math.Clamp(end,start,_sql.Value.Length);
        s.Editor.Start=start;s.Editor.End=end;_editorRevision.Value++;
        if(EditorInput() is{} input){input.Focus();input.SetSelectionRange(start,end);}
    }
    private void ReplaceEditor(int start,int end,string replacement,int selectionStart,int selectionEnd,bool history=true)
    {
        if(_busy.Value||_active.Value is null)return;
        var old=_sql.Value;start=Math.Clamp(start,0,old.Length);end=Math.Clamp(end,start,old.Length);
        if((long)old.Length-(end-start)+replacement.Length>InfluxQlEditor.MaxDocumentChars){_status.Value="编辑文档最多 64 Ki 字符。";return;}
        string next=old[..start]+replacement+old[end..];
        if(next.Length>InfluxQlEditor.MaxDocumentChars){_status.Value="编辑文档最多 64 Ki 字符。";return;}
        _suggestionsOpen.Value=false;
        if(next==old){SetEditorSelection(selectionStart,selectionEnd);return;}
        _applyingEditor=!history;
        try
        {
            var input=EditorInput();
            if(input is not null&&input.ReplaceRange(start,end,replacement,true))
            {
                if(_sql.Value!=next)SetSql(next);
                SetEditorSelection(selectionStart,selectionEnd);
            }
            else
            {
                SetSql(next);
                var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;
                var session=_active.Value;var tab=session?.Tab;var generation=_generation;
                dispatcher?.Post(()=>{if(generation==_generation&&ReferenceEquals(session,_active.Value)&&ReferenceEquals(session?.Tab,tab)&&_sql.Value==next)SetEditorSelection(selectionStart,selectionEnd);});
            }
        }
        finally{_applyingEditor=false;}
    }
    private void UndoEditor(bool redo)
    {
        if(_busy.Value||_active.Value is not{} s)return;
        var from=redo?s.Editor.Redo:s.Editor.Undo;var to=redo?s.Editor.Undo:s.Editor.Redo;
        if(from.Count==0)return;
        var (a,b)=Selection();to.Add(new(_sql.Value,a,b));EditorSession.Trim(to);
        var previous=from[^1];from.RemoveAt(from.Count-1);
        ReplaceEditor(0,_sql.Value.Length,previous.Text,previous.Start,previous.End,false);
        _editorRevision.Value++;
    }
    private void FormatEditor()
    {
        var (a,b)=Selection();
        if(a==b){a=0;b=_sql.Value.Length;}
        try{var formatted=InfluxQlEditor.Format(_sql.Value[a..b]);ReplaceEditor(a,b,formatted,a,a+formatted.Length);}
        catch(ArgumentException ex){_status.Value=ex.Message;}
    }
    private void CommentEditor()
    {
        var(a,b)=Selection();
        try{var result=InfluxQlEditor.ToggleComment(_sql.Value,a,b);ReplaceEditor(0,_sql.Value.Length,result.Text,result.Start,result.End);}
        catch(ArgumentException ex){_status.Value=ex.Message;}
    }
    private void FindEditor()
    {
        string term=_findText.Value;if(string.IsNullOrEmpty(term))return;
        var (_,b)=Selection();var text=_sql.Value;
        int index=text.IndexOf(term,b,StringComparison.OrdinalIgnoreCase);
        if(index<0&&b>0)index=text.IndexOf(term,StringComparison.OrdinalIgnoreCase);
        if(index<0){_status.Value="未找到匹配文本。";return;}
        SetEditorSelection(index,index+term.Length);_status.Value="已定位匹配文本。";
    }
    private void ReplaceEditorSearch(bool all)
    {
        if(_busy.Value||string.IsNullOrEmpty(_findText.Value))return;
        string term=_findText.Value;
        if(all)
        {
            long length=_sql.Value.Length;int at=0;
            while((at=_sql.Value.IndexOf(term,at,StringComparison.OrdinalIgnoreCase))>=0)
            {length+=(long)_replaceText.Value.Length-term.Length;if(length>InfluxQlEditor.MaxDocumentChars){_status.Value="替换后文档过大。";return;}at+=term.Length;}
            var result=_sql.Value.Replace(term,_replaceText.Value,StringComparison.OrdinalIgnoreCase);
            ReplaceEditor(0,_sql.Value.Length,result,0,0);return;
        }
        var(a,b)=Selection();
        if(b<=a||!_sql.Value[a..b].Equals(term,StringComparison.OrdinalIgnoreCase)){FindEditor();return;}
        ReplaceEditor(a,b,_replaceText.Value,a,a+_replaceText.Value.Length);
    }
    private IReadOnlyList<EditorStatement>? PrepareEditorStatements(WorkspaceSession session,bool current)
    {
        try
        {
            var(a,b)=Selection();
            return current?InfluxQlEditor.PrepareCurrent(_sql.Value,a,b,session.Profile.Database is not null):
                InfluxQlEditor.Prepare(_sql.Value,session.Profile.Database is not null);
        }
        catch(ArgumentException ex){_status.Value="只读校验未通过："+ex.Message;return null;}
    }
    private void RecordEditorHistory(WorkspaceSession s,IReadOnlyList<EditorStatement> statements)
    {
        string sql=string.Join(";\n",statements.Select(x=>x.Query));var item=new HistoryItem(_queryDatabase.Value,sql,DateTimeOffset.Now);
        s.Editor.History.RemoveAll(x=>x.Database==item.Database&&x.Sql==item.Sql);s.Editor.History.Insert(0,item);
        while(s.Editor.History.Count>30||s.Editor.History.Sum(h=>(long)h.Sql.Length)>512*1024)s.Editor.History.RemoveAt(s.Editor.History.Count-1);_editorRevision.Value++;
    }
    private void UpdateEditorSuggestions(bool force)
    {
        if(_busy.Value||_active.Value is null){_editorSuggestions.Value=[];return;}
        var(a,b)=Selection();if(a!=b&&!force){_editorSuggestions.Value=[];return;}
        _editorSuggestions.Value=InfluxQlEditor.Suggest(_sql.Value,b,_measurements.Value,
            ColumnValues(_fields.Value,"fieldKey"),ColumnValues(_tags.Value,"tagKey"),_measurement.Value,_tagKey.Value,ColumnValues(_tagValues.Value,"value"),force);
        _suggestionIndex.Value=0;
    }
    private void OpenEditorSuggestions()
    {
        if(_busy.Value||_active.Value is not{} s)return;
        _suggestionsOpen.Value=true;UpdateEditorSuggestions(true);
        string db=_queryDatabase.Value,measurement=_measurement.Value,sql=_sql.Value;
        if(_metadataView.Value is not null||string.IsNullOrWhiteSpace(db)||_fields.Value is not null&&_tags.Value is not null&&_measurements.Value.Count>0)return;
        try{_completionRequest?.Cancel();}catch(ObjectDisposedException){}
        var dispatcher=Reactive.CurrentThreadDispatcher??Reactive.DefaultDispatcher;if(dispatcher is null)return;
        var source=new CancellationTokenSource(TimeSpan.FromSeconds(5));_completionRequest=source;long generation=_generation;
        bool loadMeasurements=_measurements.Value.Count==0,loadFields=_fields.Value is null,loadTags=_tags.Value is null;
        _=Task.Run(async()=>
        {
            IReadOnlyList<string>? measurements=null;QueryResultPage? fields=null,tags=null;
            try
            {
                if(loadMeasurements)measurements=await s.Client.ListMeasurementsAsync(db,source.Token).ConfigureAwait(false);
                if(!string.IsNullOrWhiteSpace(measurement))
                {
                    if(loadFields)fields=await s.Client.ListFieldKeysAsync(db,measurement,source.Token).ConfigureAwait(false);
                    if(loadTags)tags=await s.Client.ListTagKeysAsync(db,measurement,source.Token).ConfigureAwait(false);
                }
            }catch{}
            finally{source.Dispose();}
            try{dispatcher.Post(()=>
            {
                if(!ReferenceEquals(_completionRequest,source)||generation!=_generation||!ReferenceEquals(_active.Value,s)||
                    _queryDatabase.Value!=db||_measurement.Value!=measurement||_sql.Value!=sql||_busy.Value||!_suggestionsOpen.Value)return;
                _completionRequest=null;
                if(measurements is not null&&_measurements.Value.Count==0)_measurements.Value=measurements;
                if(fields is not null&&_fields.Value is null){_fields.Value=fields;_fieldMetaOffset.Value=0;}
                if(tags is not null&&_tags.Value is null){_tags.Value=tags;_tagMetaOffset.Value=0;}
                UpdateEditorSuggestions(true);
            });}catch(InvalidOperationException){}
        });
    }
    private void AcceptSuggestion(EditorSuggestion suggestion)
    {
        if(!_editorSuggestions.Value.Contains(suggestion))return;
        ReplaceEditor(suggestion.Start,suggestion.End,suggestion.Insertion,
            suggestion.Start+suggestion.Insertion.Length-(suggestion.Kind=="函数"?1:0),
            suggestion.Start+suggestion.Insertion.Length-(suggestion.Kind=="函数"?1:0));
    }
    private void EditorKey(KeyEvent e)
    {
        if(_busy.Value||_managementMode.Value||e.IsComposing||EditorInput()?.IsComposing==true||
           e.Modifiers.HasFlag(KeyModifiers.Alt)||e.Modifiers.HasFlag(KeyModifiers.AltGraph))return;
        bool ctrl=e.Modifiers.HasFlag(KeyModifiers.Control)||e.HasPrimaryModifier;
        bool shift=e.Modifiers.HasFlag(KeyModifiers.Shift);Action? action=null;
        if(ctrl)
        {
            action=e.PhysicalKey switch
            {
                PhysicalKey.Enter or PhysicalKey.NumpadEnter=>()=>StartStreamQuery(!shift),
                PhysicalKey.Space=>OpenEditorSuggestions,
                PhysicalKey.Slash=>CommentEditor,
                PhysicalKey.KeyF when shift=>FormatEditor,
                PhysicalKey.KeyF=>()=>_searchOpen.Value=true,
                PhysicalKey.KeyZ=>()=>UndoEditor(shift),
                PhysicalKey.KeyY=>()=>UndoEditor(true),
                _=>null
            };
        }
        else if(_suggestionsOpen.Value&&_editorSuggestions.Value.Count>0)
        {
            if(e.PhysicalKey==PhysicalKey.ArrowDown)action=()=>_suggestionIndex.Value=(_suggestionIndex.Value+1)%_editorSuggestions.Value.Count;
            if(e.PhysicalKey==PhysicalKey.ArrowUp)action=()=>_suggestionIndex.Value=(_suggestionIndex.Value+_editorSuggestions.Value.Count-1)%_editorSuggestions.Value.Count;
            if(e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.Tab)action=()=>AcceptSuggestion(_editorSuggestions.Value[_suggestionIndex.Value]);
        }
        if(e.PhysicalKey==PhysicalKey.Escape&&_suggestionsOpen.Value)action=()=>_suggestionsOpen.Value=false;
        if(e.PhysicalKey==PhysicalKey.F3)action=FindEditor;
        if(action is not null){e.PreventDefault();e.StopPropagation();action();}
    }
    private IReadOnlyList<InputHighlightSpan> EditorHighlights(string text)
    {
        try
        {
            bool dark=_settings.Value.Theme==UiTheme.Dark;
            if(_settings.Value.Theme==UiTheme.System)
            {
                var root=Root?.RootElement;
                string? variant=root?.GetAttribute("data-theme")??root?.GetAttributeOverride("data-theme");
                if(string.Equals(variant,"dark",StringComparison.OrdinalIgnoreCase))dark=true;
                else if(!string.Equals(variant,"light",StringComparison.OrdinalIgnoreCase))
                {
                    // The Fluent theme can follow native/media appearance independently of an
                    // explicit settings value. Use its actual inherited text color when available.
                    if(root?.ComputedStyle is{} style)
                    {
                        var color=style.ResolveColor(style.Color);
                        dark=(color.R+color.G+color.B)/3f>.55f;
                    }
                    else dark=AppTheme.Current?.Contains("dark",StringComparison.OrdinalIgnoreCase)==true;
                }
            }
            if(_highlightText==text&&_highlightDark==dark)return _highlightCache;
            var spans=new List<InputHighlightSpan>();
            foreach(var t in InfluxQlEditor.Lex(text))
            {
                string? hex=t.Kind switch
                {
                    EditorTokenKind.Keyword=>dark?"#80b7ff":"#174eaa",
                    EditorTokenKind.String or EditorTokenKind.QuotedIdentifier=>dark?"#9bd58d":"#276629",
                    EditorTokenKind.Regex=>dark?"#ffc680":"#8a4600",
                    EditorTokenKind.Number=>dark?"#d6aeff":"#70429b",
                    EditorTokenKind.Comment=>dark?"#a0a8b0":"#626b75",
                    EditorTokenKind.Invalid=>dark?"#ff8787":"#b42318",_=>null
                };
                if(hex is not null)spans.Add(new(t.Start,t.End,null,Color.Parse(hex)));
                if(spans.Count>=4096)break;
            }
            _highlightText=text;_highlightDark=dark;_highlightCache=spans.AsReadOnly();return _highlightCache;
        }catch{return [];}
    }

    private Node[] BuildEditorCommands(bool busy)
    {
        _=_editorRevision.Value;
        var session=_active.Value!;
        return [
            Menu("editor-actions","编辑",true,
                MenuAction("editor-format","格式化    Ctrl+Shift+F",FormatEditor,!busy),
                MenuAction("editor-comment","注释 / 取消    Ctrl+/",CommentEditor,!busy),
                MenuAction("editor-undo","撤销    Ctrl+Z",()=>UndoEditor(false),!busy&&session.Editor.Undo.Count>0),
                MenuAction("editor-redo","重做    Ctrl+Y",()=>UndoEditor(true),!busy&&session.Editor.Redo.Count>0)),
            ActionButton("editor-complete","补全",OpenEditorSuggestions,!busy),
            ActionButton("editor-search","查找 / 替换",()=>_searchOpen.Value=!_searchOpen.Value,!busy),
            ActionButton("editor-history","历史",()=>_historyOpen.Value=!_historyOpen.Value,!busy)
        ];
    }
    private Node BuildSqlEditor(bool busy)
    {
        _=_editorRevision.Value;var session=_active.Value!;
        var tab=session.Tab;
        bool Current()=>ReferenceEquals(_active.Value,session)&&ReferenceEquals(session.Tab,tab);
        int caret=Math.Clamp(session.Editor.End,0,_sql.Value.Length);
        int line=1,col=1;
        for(int i=0;i<caret;i++){if(_sql.Value[i]=='\n'){line++;col=1;}else if(_sql.Value[i]!='\r')col++;}
        var nodes=new List<Node>{
            new TextArea{Key=tab,Id="sql-editor",AriaLabel="InfluxQL",Value=_sql.Value,OnInput=e=>{if(Current())SetSql(e.Value);},
                OnSelectionChange=e=>{if(Current())OnEditorSelection(e);},OnKeyDownCapture=e=>{if(Current())EditorKey(e);},HighlightSpans=EditorHighlights(_sql.Value),
                Disabled=busy,AutoCorrect="off",AutoCapitalize="none",ShowSuggestions=false,
                Class="editor-input",Style="flex:1;min-height:75px;width:100%;font-family:Consolas,monospace;font-size:14px;background-color:var(--aw-control);color:var(--aw-text);"},
            new Text($"第 {line} 行 / 第 {col} 列 · {_sql.Value.Length:N0} 字符"){Class="editor-caption"}
        };
        if(_suggestionsOpen.Value)
        {
            var options=new List<Node>{new Text("候选"){Class="note"}};
            for(int i=0;i<_editorSuggestions.Value.Count;i++){int n=i;var item=_editorSuggestions.Value[i];options.Add(ActionButton("editor-suggestion-"+n,item.Label+" · "+item.Kind,()=>AcceptSuggestion(item),!busy,i==_suggestionIndex.Value));}
            if(_editorSuggestions.Value.Count==0)options.Add(new Text("暂无候选"){Class="note"});
            nodes.Add(new Div{Class="editor-extra",Children=[..options]});
        }
        if(_searchOpen.Value)nodes.Add(new Div{Class="editor-extra",Children=[
            Field("搜索（忽略大小写）","editor-find",_findText.Value,v=>_findText.Value=v,!busy),
            Field("替换为","editor-replace",_replaceText.Value,v=>_replaceText.Value=v,!busy),
            new Div{Class="row",Children=[ActionButton("editor-find-next","查找下一个 F3",FindEditor,!busy),ActionButton("editor-replace-one","替换所选",()=>ReplaceEditorSearch(false),!busy),
                ActionButton("editor-replace-all","替换全部",()=>ReplaceEditorSearch(true),!busy)]}
        ]});
        if(_historyOpen.Value)
        {
            nodes.Add(ActionButton("editor-clear-history","清除本会话历史",()=>{session.Editor.History.Clear();_editorRevision.Value++;},!busy));
            nodes.Add(new Div{Class="editor-extra",Children=[..session.Editor.History.Select((h,i)=>(Node)ActionButton("editor-history-"+i,
                h.At.ToString("HH:mm:ss")+" · "+h.Database+" · "+new ResultValue(ResultValueKind.String,h.Sql).DisplayText(100),
                ()=>{if(h.Database==_queryDatabase.Value)ReplaceEditor(0,_sql.Value.Length,h.Sql,h.Sql.Length,h.Sql.Length);else _status.Value="该历史属于其他数据库，请先切换目标库。";},!busy))]});
        }
        return new Div{Class="editor-shell",Children=[..nodes]};
    }
}
