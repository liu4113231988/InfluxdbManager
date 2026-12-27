using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;
using AwAUI.Themes.Fluent;
using AwAUI.Threading;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal static partial class ConnectionUiSmoke
{
    // Layout is measured by the actual framework, with the software renderer and portable test font.
    // It complements native-window startup and user Windows DPI/IME acceptance, not replaces them.
    internal static void VerifyWorkbenchLayout()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-workbench-"+Guid.NewGuid().ToString("N"));
        var store=ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"));
        var original=Reactive.CurrentThreadDispatcher;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var requests=new ConcurrentQueue<string>();
        var server=ServeEditorAsync(listener,requests,timeout.Token);
        var platform=new HeadlessPlatform();
        var options=new WindowOptions { Size=new Size(1280,800) };
        var window=(HeadlessWindow)platform.CreateWindow(options);
        try
        {
            using var host=new UIHost(window,new SoftwareRenderBackend(),new TestTextEngine(BasicTextShaper.Instance,2048),
                platform.Dispatcher,platform.HeadlessSettings,options);
            host.UseFluentTheme();
            host.Mount(new MainPage(store));
            var root=host.Root;
            void Frame(){ for(int i=0;i<3;i++){platform.RunFrame();host.RunFrame();} }
            void ClickLayout(string id){Click(root,id);Frame();}
            void WaitLayout(string label)
            {
                while(!root.RootElement.TextContent.Contains(label,StringComparison.Ordinal))
                {timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(5);}
            }
            Rect Bounds(string id)=>Find(root.RootElement,id).GetBoundingClientRect();
            void CheckLayout(float width,float height)
            {
                Frame();
                var menu=Bounds("main-menu");var left=Bounds("object-explorer");var editor=Bounds("editor-pane");
                var input=Bounds("sql-editor");var result=Bounds("result-pane");var grid=Bounds("result-grid");
                Require(menu.Y < left.Y && left.X < editor.X && editor.X+editor.Width<=width+2,"Workbench regions misplaced.");
                Require(left.Width >= 160 && left.Width < width*.48 && editor.Y + editor.Height <= result.Y+1,"Explorer/editor proportions invalid.");
                Require(input.Height>=74 && grid.Height>=59 && grid.Y>=result.Y && grid.Y+grid.Height<=height+1,"Editor/result viewport collapsed or clipped.");
            }
            void Drag(string id,float dx,float dy)
            {
                var grip=Find(root.RootElement,id).Children[1];
                Require(grip.GetAttribute("role")=="separator","Native splitter handle absent.");
                var b=grip.GetBoundingClientRect();var start=new Point(b.X+b.Width/2,b.Y+b.Height/2);var end=new Point(start.X+dx,start.Y+dy);
                RawPointerEvent Event(RawPointerEventType type,Point position,PointerButtons button,PointerButtons buttons)=>
                    new(type,PointerType.Mouse,1,position,button,buttons,KeyModifiers.None,TimeSpan.Zero,0,0,0,true);
                root.Input.DispatchPointer(Event(RawPointerEventType.Down,start,PointerButtons.Left,PointerButtons.Left),grip);Frame();
                root.Input.DispatchPointer(Event(RawPointerEventType.Move,end,PointerButtons.None,PointerButtons.Left),grip);Frame();
                root.Input.DispatchPointer(Event(RawPointerEventType.Up,end,PointerButtons.Left,PointerButtons.None),grip);Frame();
            }
            Frame();
            Require(FindOrNull(root.RootElement,"connection-edit-dialog") is null,"Initial screen should not be a form.");
            ClickLayout("back");
            Require(FindOrNull(root.RootElement,"saved-connections-table") is not null,"Connection list dialog missing.");
            Require(Bounds("connection-list-dialog").Width>=500&&Bounds("connection-list-dialog").Height>=250,"Manager dialog collapsed.");
            ClickLayout("manager-new");
            Require(Bounds("connection-edit-dialog").Width>=500&&Bounds("host").Width>100&&Bounds("port").Width>50,"Connection editor columns collapsed.");
            window.Resize(new Size(920,660),1);Frame();
            var form=Bounds("connection-edit-dialog");var save=Bounds("save");
            Require(form.X>=0&&form.X+form.Width<=920&&save.Y+save.Height<=660,"Connection dialog clipped in narrow window.");
            window.Resize(new Size(1280,800),1);Frame();
            Require(FindOrNull(root.RootElement,"host") is not null&&FindOrNull(root.RootElement,"port") is not null,"Host/port editor missing.");
            var hostField=Find(root.RootElement,"host");
            Require(hostField.Focus(),"Text input focus failed.");Frame();
            var shell=hostField;while(!shell.Classes.Contains("aw-textbox")&&shell.Parent is {} parent)shell=parent;
            Require(shell.Classes.Contains("aw-textbox")&&shell.ComputedStyle is {} lightStyle&&(lightStyle.OutlineWidth<=1||lightStyle.OutlineStyle==AwAUI.Css.Values.CssLineStyle.None),"Text box still has the bright 2px focus outline: "+shell.ComputedStyle?.OutlineWidth+" "+shell.ComputedStyle?.OutlineStyle);
            Set(root,"name","Layout fixture");
            Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/editor");
            Set(root,"database","db");ClickLayout("save");Require(FindOrNull(root.RootElement,"saved-connections-table") is not null,"Save did not return to manager.");ClickLayout("open-query");
            WaitLayout("测量列表：2 项");ClickLayout("measurement-m");
            ObjectClick(root,"measurement-m","FieldKeys");Frame();WaitLayout("字段：1 项");
            Require(Find(root.RootElement,"metadata-grid").TextContent.Contains("integer"),"Fields did not display in result pane.");ClickLayout("metadata-back");
            Set(root,"sql-editor","SELECT value FROM m");ClickLayout("run-sql");WaitLayout("查询完成：1 个结果集 / 1 行");
            CheckLayout(1280,800);
            int beforeInfo=requests.Count;
            ClickLayout("menu-about");AssertSingleDialogHeading(root,"关于 InfluxdbManager");
            Require(FindOrNull(root.RootElement,"configuration-dialog") is not null&&FindOrNull(root.RootElement,"settings-save") is null&&
                root.RootElement.TextContent.Contains(ManagerApplication.VersionLabel),"About menu still routes to editable settings.");
            Require(FindOrNull(root.RootElement,"result-0-1") is not null,"About replaced the query workspace.");
            ClickLayout("config-back");
            ClickLayout("configuration-settings");AssertSingleDialogHeading(root,"系统设置");
            Require(FindOrNull(root.RootElement,"settings-save") is not null&&FindOrNull(root.RootElement,"result-0-1") is not null,"Settings did not preserve query workspace.");
            Set(root,"settings-batch","2");ClickLayout("config-back");
            ClickLayout("configuration-settings");
            Require(((InputElement)Find(root.RootElement,"settings-batch")).Value=="1000","Closing settings saved unsaved draft.");
            ClickLayout("configuration-dialog-maximize");Frame();
            var configFrame=Walk(root.RootElement).Single(e=>e.Classes.Contains("app-dialog-frame")).GetBoundingClientRect();
            var settingsSave=Bounds("settings-save");
            Require(configFrame.Width>1100&&settingsSave.Y+settingsSave.Height<=800&&settingsSave.Height>=20,"Maximized settings footer clipped: "+configFrame+" / "+settingsSave);
            ClickLayout("configuration-dialog-maximize");ClickLayout("config-back");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&
                FindOrNull(root.RootElement,"result-0-1") is not null&&requests.Count==beforeInfo,"Configuration modal reloaded or lost query.");
            CheckLayout(1280,800);
            Require(!Find(root.RootElement,"object-explorer").TextContent.Contains("右键操作"),"Redundant right-click heading is visible.");
            Require(Find(root.RootElement,"result-0-0").TextContent.Contains("2026-12-26T00:00:00.123456789Z"),"Rendered precise time lost.");
            var before=Bounds("object-explorer").Width;var top=Bounds("editor-pane").Height;
            Drag("workspace-splitter",65,0);Drag("query-splitter",0,-40);
            Require(Bounds("object-explorer").Width>before+30&&Bounds("editor-pane").Height<top-20,"Splitter drag did not resize panes.");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&FindOrNull(root.RootElement,"result-0-1") is not null,"Resize lost query/result.");
            Drag("workspace-splitter",-65,0);Drag("query-splitter",0,40);
            ClickLayout("measurement-m");Require(FindOrNull(root.RootElement,"load-fields") is null,"Tree still contains field operation buttons.");
            OpenObjectMenu(root,"measurement-m");Frame();
            Require(FindOrNull(root.RootElement,"object-action-FieldKeys") is not null&&FindOrNull(root.RootElement,"object-action-DropMeasurement") is not null,"Measurement context commands missing.");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&FindOrNull(root.RootElement,"result-0-1") is not null,"Right-click alone changed query/result.");
            var esc=new RawKeyEvent(RawKeyEventType.Down,PhysicalKey.Escape,KeyModifiers.None,false,0,TimeSpan.Zero,"Escape");root.Input.DispatchKey(esc,"Escape");Frame();
            Require(FindOrNull(root.RootElement,"object-action-FieldKeys") is null,"Escape failed to dismiss context menu.");
            var chevron=Bounds("tree-disclose-db");var dbTitle=Bounds("db-db");
            Require(chevron.Width>=16&&chevron.X+chevron.Width<=dbTitle.X+2&&dbTitle.Width>60,"Tree disclosure and database title overlap or collapsed.");
            ClickLayout("tree-disclose-db");Require(FindOrNull(root.RootElement,"measurement-m") is null&&FindOrNull(root.RootElement,"result-0-1") is not null,"Disclosure did not collapse independently.");
            ClickLayout("tree-disclose-db");Require(FindOrNull(root.RootElement,"measurement-m") is not null&&FindOrNull(root.RootElement,"result-0-1") is not null,"Disclosure did not retain query/result.");
            ClickLayout("db-db");Require(FindOrNull(root.RootElement,"measurement-m") is null,"Database branch did not collapse.");
            ClickLayout("db-db");Require(FindOrNull(root.RootElement,"measurement-m") is not null,"Database branch did not restore.");
            var session=SessionIds(root).Single();ClickLayout(session);Require(FindOrNull(root.RootElement,"db-db") is null,"Session branch did not collapse.");
            ClickLayout(session);Require(FindOrNull(root.RootElement,"db-db") is not null && FindOrNull(root.RootElement,"result-0-1") is not null,"Session expansion lost state.");
            window.Resize(new Size(920,660),1);CheckLayout(920,660);
            ClickLayout("query-tab-add");CheckLayout(920,660);
            Require(Bounds("query-tabs").Height>=24&&Bounds("query-tab-1").Width>25&&Bounds("query-tab-2").Width>25,"Tab header compressed.");
            ClickLayout("query-tab-1");Require(FindOrNull(root.RootElement,"result-0-1") is not null,"Small-window tab switch lost result.");
            ClickLayout("query-tab-close-2");CheckLayout(920,660);

            FluentTheme.SetVariant(root,FluentThemeVariant.Dark);Frame();CheckLayout(920,660);
            var darkField=Find(root.RootElement,"tree-filter");Require(darkField.Focus(),"Dark text input focus failed.");Frame();
            var darkShell=darkField;while(!darkShell.Classes.Contains("aw-textbox")&&darkShell.Parent is {} darkParent)darkShell=darkParent;
            Require(darkShell.Classes.Contains("aw-textbox")&&darkShell.ComputedStyle is {} darkStyle&&(darkStyle.OutlineWidth<=1||darkStyle.OutlineStyle==AwAUI.Css.Values.CssLineStyle.None),"Dark text box still has a bright focus outline: "+darkShell.ComputedStyle?.OutlineWidth+" "+darkShell.ComputedStyle?.OutlineStyle);
            window.Resize(new Size(1600,900),1);CheckLayout(1600,900);
            // Real menu trigger → semantic menu item → back, without mutating saved query.
            foreach(var menuId in new[]{"menu-file","menu-connection","menu-edit","menu-query","menu-database","menu-tools","menu-help"})
            {
                var trigger=Walk(Find(root.RootElement,menuId)).First(e=>e.Classes.Contains("aw-drop-down-button-trigger"));
                var indicators=Walk(trigger).Where(e=>e.GetAttribute("part")=="indicator").ToArray();
                Require(indicators.Length==0||indicators.All(e=>e.GetBoundingClientRect().Width<=1||e.GetBoundingClientRect().Height<=1),"Visible arrow in top menu: "+menuId);
                root.Input.Click(trigger);Frame();
                var rows=Walk(root.RootElement).Where(e=>e.Classes.Contains("main-menu-label")).ToArray();
                Require(rows.Length>0,"Menu content absent: "+menuId);
                var positions=rows.Select(e=>e.Children[0].GetBoundingClientRect().X).ToArray();
                Require(positions.All(x=>Math.Abs(x-positions[0])<2),"Menu labels not left aligned: "+menuId);
                root.Input.DispatchKey(esc,"Escape");Frame();
            }
            var menu=Walk(Find(root.RootElement,"menu-database")).First(e=>e.Classes.Contains("aw-drop-down-button-trigger"));
            root.Input.Click(menu);Frame();
            var labels=Walk(root.RootElement).Where(e=>e.Classes.Contains("main-menu-label")).ToArray();
            Require(labels.Length==13,"Missing menu rows.");
            var content=labels.Select(e=>e.Children[0].GetBoundingClientRect()).ToArray();
            Require(content.All(b=>Math.Abs(b.X-content[0].X)<2),"Main menu labels are not left-aligned: "+string.Join(",",content.Select(b=>b.X)));
            ClickLayout("menu-manage-objects");Require(FindOrNull(root.RootElement,"manage-create-db") is not null&&FindOrNull(root.RootElement,"management-dialog-body") is not null,"Database menu did not open modal.");
            Require(FindOrNull(root.RootElement,"sql-editor") is not null&&FindOrNull(root.RootElement,"result-0-1") is not null&&FindOrNull(root.RootElement,"manage-objects") is null,"Modal replaced query or retained redundant button.");
            Require(Find(root.RootElement,"run-sql").IsDisabled,"Query allowed through management modal.");
            var modal=Bounds("management-dialog-body");var closeButton=Bounds("back-to-query");
            Require(modal.Width>400&&modal.Y>=0&&closeButton.Y+closeButton.Height<=900,"Management dialog not bounded.");
            ClickLayout("back-to-query");Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&requests.Count(q=>q.StartsWith("SELECT "))==1,"Menu navigation lost result or re-executed query.");
            CheckLayout(1600,900);
            // Scoped connection: destructive database/global actions are shown disabled.
            Require(Find(root.RootElement,session).Focus(),"Could not focus connection node.");
            var contextKey=new RawKeyEvent(RawKeyEventType.Down,PhysicalKey.F10,KeyModifiers.Shift,false,0,TimeSpan.Zero,"F10");
            root.Input.DispatchKey(contextKey,"F10");Frame();
            Require(ObjectMenuItem(root,"CreateDatabase").IsDisabled&&ObjectMenuItem(root,"Users").IsDisabled,"Scoped connection exposed prohibited server operations.");
            root.Input.DispatchKey(esc,"Escape");Frame();
            OpenObjectMenu(root,"db-db");Frame();
            Require(ObjectMenuItem(root,"DropDatabase").IsDisabled&&ObjectMenuItem(root,"ContinuousQueries").IsDisabled,"Scoped connection exposed prohibited DB/CQ operations.");
            root.Input.DispatchKey(esc,"Escape");Frame();
            ObjectClick(root,"measurement-m","DropMeasurement");Frame();
            Require(root.RootElement.TextContent.Contains("DROP MEASUREMENT")&&FindOrNull(root.RootElement,"delete-object-dialog") is not null&&FindOrNull(root.RootElement,"manage-confirm-name") is null,"Delete menu did not prepare click-to-confirm modal.");
            ClickLayout("manage-cancel");Require(FindOrNull(root.RootElement,"result-0-1") is not null,"Cancel deletion lost query result.");
            ObjectClick(root,"measurement-m","DropSeries");Frame();
            Require(root.RootElement.TextContent.Contains("DROP SERIES FROM")&&FindOrNull(root.RootElement,"delete-object-dialog") is not null,"Series menu didn't route exact target.");
            ClickLayout("manage-cancel");
            ObjectClick(root,"db-db","Backfill");Frame();
            Require(FindOrNull(root.RootElement,"backfill-start") is not null&&FindOrNull(root.RootElement,"series-filter") is null,"Backfill not focused.");
            ClickLayout("back-to-query");
            Require(requests.Count(q=>q.StartsWith("SELECT "))==1,"Context actions unexpectedly executed query.");
            ClickLayout("back");
            Require(FindOrNull(root.RootElement,"saved-connections-table") is not null,"Connection list did not open over workspace.");
            ClickLayout("manager-close");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&FindOrNull(root.RootElement,"result-0-1") is not null,"Closing manager lost workspace.");
            Require(FindOrNull(root.RootElement,"result-horizontal-scrollbar-thumb") is null,"Unneeded horizontal scrollbar visible for narrow result.");
            // Wide result: actual horizontal thumb hit path, not a column page.
            window.Resize(new Size(1280,800),1);Frame();
            Set(root,"sql-editor","SELECT * FROM m LIMIT 100");ClickLayout("run-sql");WaitLayout("查询完成：1 个结果集 / 100 行");
            var wideGrid=Find(root.RootElement,"result-grid");
            var wideScroll=wideGrid.ScrollController??throw new Exception("Result scroll missing.");
            Require(wideScroll.MaxOffset.X>20000,"Wide result extent missing: "+wideScroll.MaxOffset.X);
            Require(new[]{"prev-rows","next-rows","prev-cols","next-cols"}.All(id=>FindOrNull(root.RootElement,id) is null),"Obsolete row/column controls still present.");
            var rail=Find(root.RootElement,"result-horizontal-scrollbar");
            var track=rail.GetBoundingClientRect();var thumb=Bounds("result-horizontal-scrollbar-thumb");
            Require(track.Height>=10&&thumb.Width>0,"Horizontal scrollbar not visible.");
            Point start=new(thumb.X+thumb.Width/2,thumb.Y+thumb.Height/2),end=new(track.Right-1,start.Y);
            RawPointerEvent H(RawPointerEventType type,Point position,PointerButtons button,PointerButtons buttons)=>
                new(type,PointerType.Mouse,1,position,button,buttons,KeyModifiers.None,TimeSpan.Zero,0,0,0,true);
            root.Input.DispatchPointer(H(RawPointerEventType.Down,start,PointerButtons.Left,PointerButtons.Left),rail);Frame();
            root.Input.DispatchPointer(H(RawPointerEventType.Move,end,PointerButtons.None,PointerButtons.Left),rail);Frame();
            root.Input.DispatchPointer(H(RawPointerEventType.Up,end,PointerButtons.Left,PointerButtons.None),rail);Frame();
            Require(wideScroll.OffsetX>=wideScroll.MaxOffset.X-2&&Find(root.RootElement,"result-0-255").TextContent=="255","Horizontal drag cannot reach final column: offset="+wideScroll.OffsetX+" max="+wideScroll.MaxOffset.X+" cell="+FindOrNull(root.RootElement,"result-0-255")?.TextContent+" track="+track+" thumb="+thumb);
            Require(Walk(wideGrid).Count(e=>e.Classes.Contains("grid-cell"))<800,"Horizontal virtualization rendered too many cells.");
            var lastHeader=Bounds("result-sort-255");var lastCell=Bounds("result-0-255");
            Require(Math.Abs(lastHeader.X-lastCell.X)<2,"Horizontal header/data alignment failed.");
            ClickLayout("result-0-255");Require(root.RootElement.TextContent.Contains("field255：255"),"Wrong final-column cell.");
            var verticalRail=Find(root.RootElement,"result-vertical-scrollbar");var vTrack=verticalRail.GetBoundingClientRect();var vThumb=Bounds("result-vertical-scrollbar-thumb");
            var vStart=new Point(vThumb.X+vThumb.Width/2,vThumb.Y+vThumb.Height/2);var vEnd=new Point(vStart.X,vTrack.Bottom-1);
            root.Input.DispatchPointer(H(RawPointerEventType.Down,vStart,PointerButtons.Left,PointerButtons.Left),verticalRail);Frame();
            root.Input.DispatchPointer(H(RawPointerEventType.Move,vEnd,PointerButtons.None,PointerButtons.Left),verticalRail);Frame();
            root.Input.DispatchPointer(H(RawPointerEventType.Up,vEnd,PointerButtons.Left,PointerButtons.None),verticalRail);Frame();
            Require(Find(root.RootElement,"result-99-255").TextContent=="99255","Diagonal scroll lost last cell.");
            var beforeHeight=Bounds("result-pane").Height;Drag("query-splitter",0,-350);
            Require(Bounds("result-pane").Height>beforeHeight+75&&Bounds("sql-editor").Height>=47,"Editor minimum/splitter still prevents expanding results.");
            Require(!root.RootElement.TextContent.Contains("Native AOT · 只读查询"),"Redundant status note still present.");
            Console.WriteLine($"WIDE_GRID extent={wideScroll.MaxOffset.X:F0}, last column and row reached, result height={Bounds("result-pane").Height:F0}.");

        }
        finally
        {
            timeout.Cancel();listener.Stop();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException)when(timeout.IsCancellationRequested){}
            if(Directory.Exists(dir))Directory.Delete(dir,true);
        }
    }
}
