using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
    internal static void VerifyServerManagement()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-server-ui-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var original=Reactive.CurrentThreadDispatcher;var dispatcher=new TestDispatcher();var root=new UIRoot(dispatcher);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var mutations=new ConcurrentQueue<string>();
        var server=ServeServerAsync(listener,mutations,timeout.Token);
        try
        {
            root.Mount(new MainPage(ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"))));root.RunUntilIdle();
            string address=$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/server";
            Click(root,"new");Set(root,"name","influx account");Set(root,"address",address);Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");
            Click(root,"db-db");WaitFor(root,dispatcher,timeout.Token,"测量列表：1 项");
            Click(root,"measurement-m");Set(root,"sql-editor","SELECT value FROM m");Click(root,"run-sql");
            WaitFor(root,dispatcher,timeout.Token,"查询完成：1 个结果集 / 1 行");
            void Original(){Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&Find(root.RootElement,"result-0-1").TextContent=="42","Opening a server popup changed original query/results.");}
            Require(!Find(root.RootElement,"toolbar-users").IsDisabled,"Server accounts disabled on measurement selection.");
            Click(root,"toolbar-users");WaitFor(root,dispatcher,timeout.Token,"用户：2 项");
            Require(FindOrNull(root.RootElement,"server-user-reader") is not null,"Toolbar did not actually load users.");
            void Absent(params string[] ids){foreach(var id in ids)Require(FindOrNull(root.RootElement,id) is null,"Unrelated server control in dedicated popup: "+id);}
            Absent("server-back","server-reports","server-accounts","server-diagnostics","server-running","server-stats-module");
            Click(root,"back-to-query");Original();
            Click(root,"menu-manage-server");WaitFor(root,dispatcher,timeout.Token,"用户：2 项");
            Click(root,"server-user-reader");Click(root,"server-load-grants");WaitFor(root,dispatcher,timeout.Token,"reader 的数据库权限：1 项");
            Require(root.RootElement.TextContent.Contains("db · READ"),"Grant target not shown.");
            Click(root,"server-drop-user");
            Require(FindOrNull(root.RootElement,"delete-server-dialog") is not null&&FindOrNull(root.RootElement,"server-confirm-name") is null,"User deletion lacked safe modal.");
            Click(root,"server-cancel");Require(mutations.IsEmpty,"Cancelled user deletion was submitted.");
            Set(root,"server-name","newuser");Click(root,"server-create-user");
            Set(root,"server-confirm-name","newuser");Set(root,"server-password","fixture-secret");
            Require(((InputElement)Find(root.RootElement,"server-password")).IsPassword,"Password field not masked.");
            Set(root,"server-password-repeat","wrong");Click(root,"server-confirm");
            Require(mutations.IsEmpty,"Password mismatch posted.");
            Set(root,"server-password-repeat","fixture-secret");Click(root,"server-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器已确认管理命令成功");
            Require(mutations.Count==1&&mutations.First()=="create-user","Wrong user mutation.");
            Require(!root.RootElement.TextContent.Contains("fixture-secret")&&FindOrNull(root.RootElement,"server-password") is null,"Secret retained on completion.");
            Click(root,"server-user-newuser");Click(root,"server-set-password");Set(root,"server-confirm-name","newuser");
            Set(root,"server-password","cancel-secret");Set(root,"server-password-repeat","cancel-secret");Click(root,"server-cancel");
            Require(mutations.Count==1&&FindOrNull(root.RootElement,"server-password") is null,"Cancelled password mutation posted or retained.");

            Click(root,"back-to-query");ObjectClick(root,SessionIds(root).Single(),"Diagnostics");WaitFor(root,dispatcher,timeout.Token,"服务器诊断：2 个结果批次");
            Require(root.RootElement.TextContent.Contains("[已隐藏]")&&!root.RootElement.TextContent.Contains("diag-secret"),"Diagnostics credential not redacted.");
            Require(FindOrNull(root.RootElement,"report-property-0-0") is not null&&FindOrNull(root.RootElement,"report-property-0-1") is not null,"Diagnostic attributes not rendered individually.");
            Click(root,"report-json");
            var formatted=Find(root.RootElement,"report-json-text").TextContent;
            Require(formatted.Contains("\n")&&formatted.Contains("[已隐藏]")&&!formatted.Contains("diag-secret"),"Formatted JSON was flattened or exposed a secret.");
            using(var json=System.Text.Json.JsonDocument.Parse(formatted))
                Require(json.RootElement.GetProperty("section").GetString()=="config"&&json.RootElement.GetProperty("rows")[0].GetProperty("value").GetString()=="[已隐藏]","JSON view format invalid.");
            Click(root,"report-next");Require(Find(root.RootElement,"report-json-text").TextContent.Contains("1.12.3"),"Batch navigation did not update JSON.");
            Click(root,"report-properties");Require(Find(root.RootElement,"report-property-0-0").TextContent.Contains("Branch")&&Find(root.RootElement,"report-property-0-3").TextContent.Contains("1.12.3"),"Build metadata fields missing.");
            Require(FindOrNull(root.RootElement,"report-next-col") is null,"Report still hides properties behind column paging.");

            Require(FindOrNull(root.RootElement,"server-diagnostics-panel") is not null,"Diagnostics popup not focused.");
            Absent("server-stats-module","server-running-filter","server-refresh-accounts","server-back");
            Click(root,"back-to-query");Click(root,"menu-statistics");WaitFor(root,dispatcher,timeout.Token,"服务器统计：1 个结果批次");
            Require(FindOrNull(root.RootElement,"server-statistics-panel") is not null,"Statistics popup not focused.");
            Absent("server-diagnostics","server-running-filter","server-refresh-accounts","server-back");
            Set(root,"server-stats-module","runtime");Click(root,"server-target-stats");WaitFor(root,dispatcher,timeout.Token,"统计 runtime：1 个结果批次");
            Click(root,"back-to-query");ObjectClick(root,SessionIds(root).Single(),"Running");WaitFor(root,dispatcher,timeout.Token,"运行查询：1 项（实时快照");
            Require(FindOrNull(root.RootElement,"server-running-panel") is not null,"Running query popup not focused.");
            Absent("server-diagnostics","server-stats-module","server-refresh-accounts","server-back");
            Click(root,"server-query-42");Click(root,"server-kill");Set(root,"server-confirm-name","42");Click(root,"server-confirm");
            WaitFor(root,dispatcher,timeout.Token,"目标状态已变化");
            Require(Find(root.RootElement,"status-indicator").Classes.Contains("status-error"),"Server mutation error was shown as ready.");
            Require(mutations.Count==1,"Reused query identity killed.");
            Click(root,"server-running");WaitFor(root,dispatcher,timeout.Token,"运行查询：1 项（实时快照");
            Click(root,"server-query-42");Click(root,"server-kill");Set(root,"server-confirm-name","42");Click(root,"server-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器已接受终止请求");
            Require(mutations.Count==2&&mutations.Last()=="kill-42","Wrong KILL POST.");
            Click(root,"back-to-query");Click(root,"close-session");

            Click(root,"new");Set(root,"name","mini account");Set(root,"address",address);Click(root,"mini-backend");
            Click(root,"open-query");WaitFor(root,dispatcher,timeout.Token,"数据库列表：1 项");Click(root,"menu-manage-server");
            WaitFor(root,dispatcher,timeout.Token,"命名 Token：1 项");
            Require(FindOrNull(root.RootElement,"server-create-user") is null,"MiniInflux displayed unsupported user CRUD.");
            Set(root,"server-name","newtoken");Click(root,"server-token-permission-Read");Click(root,"server-create-token");
            Set(root,"server-confirm-name","newtoken");Click(root,"server-confirm");
            WaitFor(root,dispatcher,timeout.Token,"服务器已确认管理命令成功");
            Require(!root.RootElement.TextContent.Contains("created-secret-token"),"New token unmasked by default.");
            Click(root,"server-reveal-token");Require(root.RootElement.TextContent.Contains("created-secret-token"),"Token reveal missing.");
            Click(root,"server-clear-token");Require(!root.RootElement.TextContent.Contains("created-secret-token"),"Token not cleared.");
            Click(root,"server-token-id2");Click(root,"server-revoke-token");Require(FindOrNull(root.RootElement,"delete-server-dialog") is not null&&FindOrNull(root.RootElement,"server-confirm-name") is null,"Token revoke not modal.");Click(root,"server-confirm");
            WaitFor(root,dispatcher,timeout.Token,"状态刷新失败");
            Require(mutations.Count==4&&mutations.Last()=="revoke-token","Wrong token revoke.");
            Require(FindOrNull(root.RootElement,"server-token-id1") is not null&&FindOrNull(root.RootElement,"server-token-id2") is null,
                "Failed post-revoke refresh erased the surviving token or retained the revoked one.");
            Require(Find(root.RootElement,"status-indicator").Classes.Contains("status-error"),"Partial refresh failure had no error tone.");
            Click(root,"back-to-query");Click(root,"close-session");
        }
        finally
        {
            timeout.Cancel();listener.Stop();root.Unmount();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException) when(timeout.IsCancellationRequested){}
            Directory.Delete(dir,true);
        }
    }
    // Real layout/renderer regression: verify the two management entries from a
    // selected measurement, not only the existence of a control in the UI tree.
    internal static void VerifyManagementEntryLayout()
    {
        string dir=Path.Combine(Path.GetTempPath(),"influx-management-layout-"+Guid.NewGuid().ToString("N"));
        var original=Reactive.CurrentThreadDispatcher;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var mutations=new ConcurrentQueue<string>();
        var server=ServeServerAsync(listener,mutations,timeout.Token);
        var platform=new HeadlessPlatform();
        var options=new WindowOptions{Size=new Size(920,660)};
        var window=(HeadlessWindow)platform.CreateWindow(options);
        try
        {
            using var host=new UIHost(window,new SoftwareRenderBackend(),new TestTextEngine(BasicTextShaper.Instance,2048),
                platform.Dispatcher,platform.HeadlessSettings,options);
            host.UseFluentTheme();host.Mount(new MainPage(ConnectionStore.ForSmokeTests(Path.Combine(dir,"connections.json"))));
            var root=host.Root;
            void Frame(){for(int i=0;i<3;i++){platform.RunFrame();host.RunFrame();}}
            void WaitLayout(string text){while(!root.RootElement.TextContent.Contains(text,StringComparison.Ordinal)){timeout.Token.ThrowIfCancellationRequested();Frame();Thread.Sleep(5);}Frame();}
            void ClickLayout(string id){Click(root,id);Frame();}
            void Visible(string id)
            {
                var b=Find(root.RootElement,id).GetBoundingClientRect();
                var dialog=Walk(root.RootElement).Single(e=>e.Classes.Contains("app-dialog-frame")).GetBoundingClientRect();
                Require(b.Width>20&&b.Height>=20&&b.Y>=dialog.Y&&b.Y+b.Height<=660&&b.X>=dialog.X-2&&b.X+b.Width<=922,
                    "Management control clipped: "+id+" "+b);
            }
            Frame();ClickLayout("new");Set(root,"name","Layout server");
            Set(root,"address",$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/server");
            ClickLayout("open-query");WaitLayout("数据库列表：1 项");
            ClickLayout("db-db");WaitLayout("测量列表：1 项");ClickLayout("measurement-m");
            ClickLayout("toolbar-create");
            Visible("manage-db-name");Visible("manage-create-db");Visible("back-to-query");AssertSingleDialogHeading(root,"创建数据库");
            Require(FindOrNull(root.RootElement,"sql-editor") is not null&&FindOrNull(root.RootElement,"manage-objects") is null,"Management overlay replaced query or left redundant query button.");
            Set(root,"manage-db-name","candidate");ClickLayout("manage-create-db");
            Visible("manage-confirm");AssertSingleDialogHeading(root,"确认管理命令");ClickLayout("manage-cancel");ClickLayout("back-to-query");
            ClickLayout("measurement-m");ClickLayout("toolbar-users");WaitLayout("用户：2 项");
            Visible("server-refresh-accounts");Visible("server-user-admin");Visible("server-user-reader");Visible("back-to-query");AssertSingleDialogHeading(root,"用户与权限管理");
            Require(root.RootElement.TextContent.Contains("普通用户")&&mutations.IsEmpty,"Account list or read-only navigation failed.");
            var body=Find(root.RootElement,"management-dialog-body");
            var panel=Walk(body).First(e=>e.Classes.Contains("panel"));
            var scrollbar=panel.ScrollController??throw new Exception("Management form lacks vertical scrolling.");
            Require(scrollbar.MaxOffset.Y>0,"Long account form not scrollable.");
            var closeBefore=Find(root.RootElement,"back-to-query").GetBoundingClientRect();
            var bounds=panel.GetBoundingClientRect();
            var wheel=new RawPointerEvent(RawPointerEventType.Wheel,PointerType.Mouse,1,new Point(bounds.X+10,bounds.Y+Math.Min(65,bounds.Height/2)),PointerButtons.None,PointerButtons.None,KeyModifiers.None,TimeSpan.Zero,0,0,-1000,true);
            root.Input.DispatchPointer(wheel,panel);
            for(int tries=0;tries<30&&scrollbar.OffsetY<1;tries++){Frame();Thread.Sleep(5);}
            Require(scrollbar.OffsetY>0,"Mouse wheel did not scroll management form.");
            var closeAfter=Find(root.RootElement,"back-to-query").GetBoundingClientRect();
            Require(Math.Abs(closeBefore.Y-closeAfter.Y)<1,"Management title close scrolled away.");
            ClickLayout("back-to-query");Require(FindOrNull(root.RootElement,"management-dialog-body") is null&&FindOrNull(root.RootElement,"sql-editor") is not null,"Close failed to return to intact workspace.");
            Set(root,"sql-editor","SELECT value FROM m");ClickLayout("run-sql");WaitLayout("查询完成：1 个结果集 / 1 行");
            foreach(var (toolbar,loaded,panelId,button) in new[]{
                ("toolbar-diagnostics","服务器诊断：2 个结果批次","server-diagnostics-panel","server-diagnostics"),
                ("toolbar-stats","服务器统计：1 个结果批次","server-statistics-panel","server-target-stats"),
                ("toolbar-running","运行查询：1 项","server-running-panel","server-running")})
            {
                ClickLayout(toolbar);WaitLayout(loaded);Visible(button);Visible("back-to-query");
                Require(FindOrNull(root.RootElement,panelId) is not null&&FindOrNull(root.RootElement,"server-back") is null,"Independent popup navigation missing: "+panelId);
                Require(Find(root.RootElement,"run-sql").IsDisabled,"Query allowed through popup.");
                if(toolbar=="toolbar-diagnostics")
                {
                    var box=Find(root.RootElement,"server-report-list").GetBoundingClientRect();
                    var first=Find(root.RootElement,"report-property-0-0").GetBoundingClientRect();
                    var second=Find(root.RootElement,"report-property-0-1").GetBoundingClientRect();
                    Require(second.Y>=first.Bottom-1&&second.Right<=box.Right+1,"Report property layout does not wrap into rows.");
                    ClickLayout("report-json");
                    var json=Find(root.RootElement,"report-json-text").GetBoundingClientRect();
                    Require(json.Height>60,"JSON not rendered as multiline text.");
                    ClickLayout("report-next");ClickLayout("report-properties");
                    Require(Find(root.RootElement,"report-property-0-3").TextContent.Contains("1.12.3"),"Build version missing from property display.");
                }
                ClickLayout("back-to-query");
                Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&Find(root.RootElement,"result-0-1").TextContent=="42","Report popup changed query/result.");
            }
            Require(mutations.IsEmpty,"Opening reports sent mutations.");
            window.Resize(new Size(790,766),1);Frame();
            ClickLayout("menu-manage-retention");WaitLayout("保留策略：12 项");
            AssertSingleDialogHeading(root,"保留策略管理");
            var rpPanel=Find(root.RootElement,"retention-management-panel");
            var rpScroll=rpPanel.ScrollController??throw new Exception("RP dialog has no scroll controller.");
            Require(rpScroll.MaxOffset.Y>0&&rpScroll.MaxOffset.X<=1,"Long RP metadata overflows horizontally: "+rpScroll.MaxOffset);
            Element ModalFrame()=>Walk(root.RootElement).Single(e=>e.Classes.Contains("app-dialog-frame"));
            Rect ModalBounds()=>ModalFrame().GetBoundingClientRect();
            void CheckBounds(float width,float height)
            {
                var box=ModalBounds();
                Require(box.X>=0&&box.Y>=0&&box.Right<=width+1&&box.Bottom<=height+1,"Modal overflow: "+box);
                var footer=Find(root.RootElement,"back-to-query").GetBoundingClientRect();
                Require(footer.Bottom<=box.Bottom&&footer.Right<=box.Right,"Close header clipped.");
            }
            var policy=Find(root.RootElement,"manage-rp-0").GetBoundingClientRect();
            var scrollBox=rpPanel.GetBoundingClientRect();
            Require(policy.X>=scrollBox.X&&policy.Right<=scrollBox.Right&&policy.Height>34,"RP card did not wrap inside dialog: "+policy);
            foreach(var property in Walk(Find(root.RootElement,"manage-rp-0")).Where(e=>e.Classes.Contains("rp-policy-property")))
            {
                var r=property.GetBoundingClientRect();
                Require(r.X>=policy.X-1&&r.Right<=policy.Right+1,"RP property escaped container: "+r);
            }
            void Drag(Point start,Point finish)
            {
                root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down,PointerType.Mouse,91,start,PointerButtons.Left,PointerButtons.Left,KeyModifiers.None,TimeSpan.Zero,1,0,0,true));Frame();
                root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move,PointerType.Mouse,91,finish,PointerButtons.Left,PointerButtons.None,KeyModifiers.None,TimeSpan.Zero,1,0,0,true));Frame();
                root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up,PointerType.Mouse,91,finish,PointerButtons.None,PointerButtons.Left,KeyModifiers.None,TimeSpan.Zero,0,0,0,true));Frame();
            }
            Point Center(Element element){var rect=element.GetBoundingClientRect();return new Point(rect.X+rect.Width/2,rect.Y+rect.Height/2);}
            var originalBounds=ModalBounds();
            var grip=Center(Find(root.RootElement,"management-dialog-resize-corner"));
            Drag(grip,new Point(grip.X-65,grip.Y-75));
            var resized=ModalBounds();
            Require(resized.Width<originalBounds.Width-80&&resized.Height<originalBounds.Height-80,"Pointer resize did not update both dimensions: "+originalBounds+" -> "+resized);
            CheckBounds(790,766);
            rpPanel=Find(root.RootElement,"retention-management-panel");rpScroll=rpPanel.ScrollController!;
            Require(rpScroll.MaxOffset.Y>0&&rpScroll.MaxOffset.X<=1,"Shrinking reintroduced horizontal overflow.");
            // Actual scrollbar thumb down/move/up via hit testing, not JumpTo to move the thumb.
            rpScroll.JumpTo(0,0);Frame();
            var rpBounds=rpPanel.GetBoundingClientRect();
            var thumbStart=Center(Find(root.RootElement,"management-scrollbar-thumb"));
            Drag(thumbStart,new Point(thumbStart.X,thumbStart.Y+Math.Min(100,rpBounds.Height/3)));
            Require(rpScroll.OffsetY>1,"Actual scrollbar thumb drag did not scroll RP form.");
            var sizeButton=Find(root.RootElement,"management-dialog-maximize");
            Require(sizeButton.GetAttribute("aria-label")=="最大化弹窗"&&sizeButton.TextContent==""&&FindOrNull(root.RootElement,"management-dialog-maximize-glyph") is not null&&
                Math.Abs(sizeButton.GetBoundingClientRect().Width-Find(root.RootElement,"back-to-query").GetBoundingClientRect().Width)<2,"Maximize must be icon-only and match close size.");
            ClickLayout("management-dialog-maximize");CheckBounds(790,766);
            Require(Find(root.RootElement,"management-dialog-maximize").GetAttribute("aria-label")=="还原弹窗"&&FindOrNull(root.RootElement,"management-dialog-restore-glyph") is not null,"Restore glyph/label not updated.");
            Require(ModalBounds().Width>resized.Width+80,"Maximize failed.");
            ClickLayout("management-dialog-maximize");
            Require(Math.Abs(ModalBounds().Width-resized.Width)<2,"Restore did not recover user size.");
            var edgeBase=ModalBounds();grip=Center(Find(root.RootElement,"management-dialog-resize-right"));
            Drag(grip,new Point(grip.X+20,grip.Y));
            Require(ModalBounds().Width>edgeBase.Width+30&&Math.Abs(ModalBounds().Height-edgeBase.Height)<2,"Right-edge resize failed.");
            edgeBase=ModalBounds();grip=Center(Find(root.RootElement,"management-dialog-resize-bottom"));
            Drag(grip,new Point(grip.X,grip.Y+20));
            Require(ModalBounds().Height>edgeBase.Height+30&&Math.Abs(ModalBounds().Width-edgeBase.Width)<2,"Bottom-edge resize failed.");
            window.Resize(new Size(520,400),1);Frame();CheckBounds(520,400);
            window.Resize(new Size(630,480),1.25f);Frame();CheckBounds(root.ViewportSize.Width,root.ViewportSize.Height);
            ClickLayout("back-to-query");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&Find(root.RootElement,"result-0-1").TextContent=="42","Resize lost query workspace.");
            window.Resize(new Size(1200,900),1);Frame();
            ObjectClick(root,"db-db","ManageSeries");Frame();
            Require(Walk(ModalFrame()).Count(e=>e.Classes.Contains("dialog-close-button"))==1&&FindOrNull(root.RootElement,"management-dialog-maximize-glyph") is not null,"Dialog close duplicated or maximize ambiguous.");
            Require(!Find(root.RootElement,"series-key").IsDisabled,"Database Series filter not editable.");
            Set(root,"series-measurement","m");Set(root,"series-key","site");Set(root,"series-value","alpha");
            ClickLayout("series-db");WaitLayout("库级 Series（只读）：100000 项");
            var list=Find(root.RootElement,"series-virtual-list");
            var listScroll=list.ScrollController!;
            Require(listScroll.MaxOffset.Y>2_700_000&&Walk(list).Count(e=>e.Classes.Contains("series-virtual-row"))<=80,"Series virtual extent or realization count invalid: "+listScroll.MaxOffset.Y);
            var beforeListHeight=list.GetBoundingClientRect().Height;
            ClickLayout("management-dialog-maximize");
            list=Find(root.RootElement,"series-virtual-list");
            var maxListHeight=list.GetBoundingClientRect().Height;
            var bottomGap=ModalBounds().Bottom-list.GetBoundingClientRect().Bottom;
            Console.WriteLine($"SERIES_RESIZE: before={beforeListHeight} max={maxListHeight} gap={bottomGap}");
            Require(maxListHeight>beforeListHeight+150&&bottomGap<45,"Expanded dialog left unused list space: "+beforeListHeight+" -> "+maxListHeight+" gap "+bottomGap);
            ClickLayout("management-dialog-maximize");
            list=Find(root.RootElement,"series-virtual-list");
            Require(Math.Abs(list.GetBoundingClientRect().Height-beforeListHeight)<3,"Restored dialog did not restore list height.");
            var resizeGrip=Center(Find(root.RootElement,"management-dialog-resize-bottom"));
            Drag(resizeGrip,new Point(resizeGrip.X,resizeGrip.Y+50));
            var dragHeight=Find(root.RootElement,"series-virtual-list").GetBoundingClientRect().Height;
            Require(dragHeight>beforeListHeight+60,"Dragging dialog did not resize list.");
            window.Resize(new Size(520,400),1);Frame();CheckBounds(520,400);
            Require(Find(root.RootElement,"series-virtual-list").GetBoundingClientRect().Height>=100,"Shrinking dialog collapsed the list.");
            window.Resize(new Size(1200,900),1);Frame();
            var outer=Walk(Find(root.RootElement,"management-dialog-body")).First(e=>e.Classes.Contains("panel")).ScrollController!;
            outer.JumpTo(0,outer.MaxOffset.Y);Frame();
            var rail=Find(root.RootElement,"series-list-scrollbar").GetBoundingClientRect();
            grip=Center(Find(root.RootElement,"series-list-scrollbar-thumb"));
            Drag(grip,new Point(grip.X,rail.Bottom-2));
            Require(listScroll.OffsetY>2_700_000&&FindOrNull(root.RootElement,"series-virtual-row-99999") is not null,"Dragging Series thumb to end failed: "+listScroll.OffsetY);
            Require(Walk(Find(root.RootElement,"series-virtual-list")).Count(e=>e.Classes.Contains("series-virtual-row"))<=80,"Large Series list realized excessive nodes.");
            Require(Find(root.RootElement,"series-drop-filtered").IsDisabled&&mutations.IsEmpty,"Database-wide browse enabled deletion.");
            Require(FindOrNull(root.RootElement,"series-next") is null&&FindOrNull(root.RootElement,"series-prev") is null,"Exactly 100000 Series still displayed redundant navigation.");
            Set(root,"series-key","");Set(root,"series-value","");Set(root,"series-measurement","small");
            ClickLayout("series-filter");WaitLayout("Series 匹配结果：2953 项");
            Require(FindOrNull(root.RootElement,"series-next") is null&&FindOrNull(root.RootElement,"series-prev") is null,"Complete 2953-item view showed disabled navigation.");
            Set(root,"series-measurement","big");ClickLayout("series-filter");WaitLayout("Series 匹配结果：100000 项");
            Require(FindOrNull(root.RootElement,"series-next") is{IsDisabled:false}&&FindOrNull(root.RootElement,"series-prev") is null,"Overflow window has incorrect navigation.");
            ClickLayout("series-next");WaitLayout("Series 匹配结果：1 项；偏移 100000");
            Require(FindOrNull(root.RootElement,"series-next") is null&&FindOrNull(root.RootElement,"series-prev") is{IsDisabled:false}&&
                FindOrNull(root.RootElement,"series-virtual-row-99999") is null&&Find(root.RootElement,"series-virtual-list").TextContent.Contains("big,site=s100000"),"Tail navigation or key identity incorrect.");
            ClickLayout("series-prev");WaitLayout("Series 匹配结果：100000 项");
            Require(FindOrNull(root.RootElement,"series-next") is{IsDisabled:false}&&FindOrNull(root.RootElement,"series-prev") is null,"Return to first window did not update navigation.");
            Set(root,"series-measurement","small");
            Require(FindOrNull(root.RootElement,"series-next") is null&&FindOrNull(root.RootElement,"series-prev") is null,"Changed filter left stale navigation.");
            Console.WriteLine("SERIES_NAVIGATION: 2953, exactly 100000, 100001 across windows, return and filter invalidation.");
            ClickLayout("back-to-query");
            Console.WriteLine("SERIES_VIRTUAL: 100000 keys, actual thumb drag renders final row, bounded UI nodes, no mutation.");
            ObjectClick(root,"measurement-m","Series");Frame();WaitLayout("序列：100000 项");
            var directoryGrid=Find(root.RootElement,"metadata-grid");
            var directoryScroll=directoryGrid.ScrollController!;
            Require(directoryScroll.MaxOffset.Y>2_700_000&&Walk(directoryGrid).Count(e=>e.Classes.Contains("metadata-directory-row"))<=80&&
                FindOrNull(root.RootElement,"metadata-next-page") is null,"Measurement Series directory not virtual.");
            rail=Find(root.RootElement,"metadata-directory-scrollbar").GetBoundingClientRect();
            grip=Center(Find(root.RootElement,"metadata-directory-scrollbar-thumb"));Drag(grip,new Point(grip.X,rail.Bottom-2));
            Require(FindOrNull(root.RootElement,"metadata-directory-row-99999") is not null,"Series directory scroll did not show last item.");
            ClickLayout("metadata-back");
            Require(((InputElement)Find(root.RootElement,"sql-editor")).Value=="SELECT value FROM m"&&Find(root.RootElement,"result-0-1").TextContent=="42","Series browsing replaced previous query result.");
            ObjectClick(root,"measurement-m","TagKeys");Frame();WaitLayout("标签键：205 项");
            rail=Find(root.RootElement,"metadata-directory-scrollbar").GetBoundingClientRect();
            grip=Center(Find(root.RootElement,"metadata-directory-scrollbar-thumb"));Drag(grip,new Point(grip.X,rail.Bottom-2));
            Require(FindOrNull(root.RootElement,"metadata-directory-row-204") is not null,"Full tag key directory cannot scroll to tail.");
            ObjectClick(root,"measurement-m","TagValues");Frame();WaitLayout("标签键：205 项");
            rail=Find(root.RootElement,"metadata-keys-scrollbar").GetBoundingClientRect();
            grip=Center(Find(root.RootElement,"metadata-keys-scrollbar-thumb"));Drag(grip,new Point(grip.X,rail.Bottom-2));
            ClickLayout("tag-tag204");WaitLayout("标签值：205 项");
            rail=Find(root.RootElement,"metadata-directory-scrollbar").GetBoundingClientRect();
            grip=Center(Find(root.RootElement,"metadata-directory-scrollbar-thumb"));Drag(grip,new Point(grip.X,rail.Bottom-2));
            Require(FindOrNull(root.RootElement,"metadata-directory-row-204") is not null&&Find(root.RootElement,"metadata-grid").TextContent.Contains("v204")&&
                FindOrNull(root.RootElement,"metadata-tag-next") is null,"Tag values directory cannot select tail key/value.");
            ClickLayout("metadata-back");
            Console.WriteLine("FULL_METADATA_VIRTUAL: 100000 Series, 205 tag keys and 205 values, actual thumb drags reach last row with bounded nodes.");
            ObjectClick(root,"db-db","SearchMeasurements");Frame();
            Set(root,"measurement-search-term","m");ClickLayout("measurement-search-run");WaitLayout("查找结果：1 项");
            Element SearchList()=>Walk(ModalFrame()).Single(e=>e.Classes.Contains("measurement-search-list"));
            var searchHeight=SearchList().GetBoundingClientRect().Height;
            ClickLayout("management-dialog-maximize");
            var searchMax=SearchList().GetBoundingClientRect().Height;
            var searchOpen=Find(root.RootElement,"measurement-search-open").GetBoundingClientRect();
            Require(searchHeight>150&&searchMax>searchHeight+150&&searchOpen.Bottom<=ModalBounds().Bottom,
                $"Search list failed adaptive size: {searchHeight} -> {searchMax}; action {searchOpen}.");
            ClickLayout("back-to-query");
            Console.WriteLine($"SEARCH_RESIZE: before={searchHeight} max={searchMax}, query action retained.");

            window.Resize(new Size(790,766),1);Frame();
            ClickLayout("back");
            AssertSingleDialogHeading(root,"管理 InfluxDB 连接");
            var listBounds=ModalBounds();grip=Center(Find(root.RootElement,"connection-dialog-resize-corner"));
            Drag(grip,new Point(grip.X-70,grip.Y-40));
            Require(ModalBounds().Width<listBounds.Width-80,"Connection dialog could not resize.");
            ClickLayout("manager-new");Set(root,"name","Resize draft");
            AssertSingleDialogHeading(root,"连接设置 · 新建");
            var editorBounds=ModalBounds();grip=Center(Find(root.RootElement,"connection-dialog-resize-corner"));
            Drag(grip,new Point(grip.X+40,grip.Y+30));
            Require(ModalBounds().Width>editorBounds.Width+60&&((InputElement)Find(root.RootElement,"name")).Value=="Resize draft","Connection editor resize lost form.");
            ClickLayout("editor-cancel");ClickLayout("manager-close");
            ObjectClick(root,"measurement-m","DropMeasurement");Frame();
            AssertSingleDialogHeading(root,"确认删除数据库对象");
            var deletionBounds=ModalBounds();grip=Center(Find(root.RootElement,"delete-object-dialog-resize-corner"));
            Drag(grip,new Point(grip.X-50,grip.Y-30));
            Require(ModalBounds().Width<deletionBounds.Width-60,"Delete confirmation could not resize.");
            ClickLayout("manage-cancel");
            Require(mutations.IsEmpty,"Resize or cancel sent mutation.");
            Console.WriteLine("DIALOG_RESIZE: RP properties contained; vertical thumb drag, maximize/restore, host shrink, connection and confirmation resizing passed.");
        }
        finally
        {
            timeout.Cancel();listener.Stop();Reactive.CurrentThreadDispatcher=original;
            try{server.GetAwaiter().GetResult();}catch(OperationCanceledException){}catch(SocketException)when(timeout.IsCancellationRequested){}
            if(Directory.Exists(dir))Directory.Delete(dir,true);
        }
    }

    private static string DirectoryFixturePage(string request,bool values)
    {
        var match=System.Text.RegularExpressions.Regex.Match(request,@" OFFSET (\d+)");
        int offset=match.Success?int.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture):0;
        int count=Math.Clamp(205-offset,0,200);
        return "{\"results\":[{\"series\":[{\"columns\":"+(values?"[\"key\",\"value\"]":"[\"tagKey\"]")+",\"values\":["+
            string.Join(",",Enumerable.Range(offset,count).Select(i=>values?$"[\"tag204\",\"v{i:D3}\"]":$"[\"tag{i:D3}\"]"))+"]}]}]}";
    }
    private static string SeriesFixturePage(string request,int total=100000,string measurement="m")
    {
        var match=System.Text.RegularExpressions.Regex.Match(request,@" OFFSET (\d+)");
        int offset=match.Success?int.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture):0;
        var limitMatch=System.Text.RegularExpressions.Regex.Match(request,@" LIMIT (\d+)");
        int limit=limitMatch.Success?int.Parse(limitMatch.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture):5000;
        int count=Math.Clamp(total-offset,0,limit);
        return "{\"results\":[{\"series\":[{\"columns\":[\"key\"],\"values\":["+
            string.Join(",",Enumerable.Range(offset,count).Select(i=>$"[\"{measurement},site=s{i:D6}\"]"))+"]}]}]}";
    }
    private static async Task ServeServerAsync(TcpListener listener,ConcurrentQueue<string> mutations,CancellationToken token)
    {
        bool userCreated=false,tokenCreated=false,failTokenRefresh=false;int queryReads=0;bool killed=false;
        while(!token.IsCancellationRequested)
        {
            using var client=await listener.AcceptTcpClientAsync(token);await using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
            string first=Uri.UnescapeDataString(await reader.ReadLineAsync(token)??"");int length=0;
            for(var line=await reader.ReadLineAsync(token);!string.IsNullOrEmpty(line);line=await reader.ReadLineAsync(token))
                if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);
            string body="";
            if(length>0){var chars=new char[length];int at=0;while(at<length){int n=await reader.ReadAsync(chars.AsMemory(at),token);if(n==0)throw new EndOfStreamException();at+=n;}body=new string(chars);}
            string result;
            if(first=="POST /server/query HTTP/1.1")
            {
                string sql=Uri.UnescapeDataString(body.Replace("+"," "));
                if(sql=="q=CREATE USER \"newuser\" WITH PASSWORD 'fixture-secret'"){userCreated=true;mutations.Enqueue("create-user");}
                else if(sql=="q=KILL QUERY 42"){killed=true;mutations.Enqueue("kill-42");}
                else throw new InvalidOperationException("Unexpected admin command.");
                result="""{"results":[{"statement_id":0}]}""";
            }
            else if(first.StartsWith("GET /server/query?"))
            {
                result=first switch
                {
                    var q when q.Contains("q=SELECT value FROM m")=>"""{"results":[{"series":[{"name":"m","columns":["time","value"],"values":[["2026-01-01T00:00:00Z",42]]}]}]}""",
                    var q when q.Contains("q=SHOW MEASUREMENTS")=>"""{"results":[{"series":[{"columns":["name"],"values":[["m"]]}]}]}""",
                    var q when q.Contains("q=SHOW DATABASES")=>"""{"results":[{"series":[{"columns":["name"],"values":[["db"]]}]}]}""",
                    var q when q.Contains("q=SHOW RETENTION POLICIES")=>"{\"results\":[{\"series\":[{\"columns\":[\"name\",\"duration\",\"shardGroupDuration\",\"replicaN\",\"futureWriteLimit\",\"pastWriteLimit\",\"default\"],\"values\":["+string.Join(",",Enumerable.Range(0,12).Select(i=>$"[\"rp{i}\",\"0s\",\"168h0m0s\",1,\"0s\",\"0s\",{(i==0?"true":"false")}]"))+"]}]}]}",
                    var q when q.Contains("q=SHOW SERIES LIMIT ")=>SeriesFixturePage(q),
                    var q when q.Contains("q=SHOW SERIES FROM \"m\" LIMIT ")=>SeriesFixturePage(q),
                    var q when q.Contains("q=SHOW SERIES FROM \"small\" LIMIT ")=>SeriesFixturePage(q,2953,"small"),
                    var q when q.Contains("q=SHOW SERIES FROM \"big\" LIMIT ")=>SeriesFixturePage(q,100001,"big"),
                    var q when q.Contains("q=SHOW TAG KEYS FROM \"m\"")=>DirectoryFixturePage(q,false),
                    var q when q.Contains("q=SHOW TAG VALUES FROM \"m\" WITH KEY = \"tag204\"")=>DirectoryFixturePage(q,true),

                    var q when q.Contains("q=SHOW USERS")=>userCreated?
                    """{"results":[{"series":[{"columns":["user","admin"],"values":[["admin",true],["reader",false],["newuser",false]]}]}]}""":
                    """{"results":[{"series":[{"columns":["user","admin"],"values":[["admin",true],["reader",false]]}]}]}""",
                    var q when q.Contains("q=SHOW GRANTS FOR \"reader\"")=>"""{"results":[{"series":[{"columns":["database","privilege"],"values":[["db","READ"]]}]}]}""",
                    var q when q.Contains("q=SHOW GRANTS FOR \"newuser\"")=>"""{"results":[{}]}""",
                    var q when q.Contains("q=SHOW STATS")=>"""{"results":[{"series":[{"name":"runtime","columns":["value"],"values":[[42]]}]}]}""",
                    var q when q.Contains("q=SHOW DIAGNOSTICS")=>"""{"results":[{"series":[{"name":"config","columns":["key","value"],"values":[["password","diag-secret"]]},{"name":"build","columns":["Branch","Build Time","Commit","Version"],"values":[["unknown","","fixturecommit","1.12.3"]]}]}]}""",
                    var q when q.Contains("q=SHOW QUERIES")=>killed?"""{"results":[{}]}""":
                    ++queryReads==1?"""{"results":[{"series":[{"columns":["qid","database","query","duration"],"values":[[42,"db","SELECT a FROM m","2s"]]}]}]}""":
                    """{"results":[{"series":[{"columns":["qid","database","query","duration"],"values":[[42,"db","SELECT b FROM m","2s"]]}]}]}""",
                    _=>throw new InvalidOperationException("Unexpected server read.")
                };
            }
            else if(first=="GET /server/admin/api/tokens HTTP/1.1")
                result=failTokenRefresh?"""{"error":"fixture refresh failed"}""":tokenCreated?"""[{"id":"id1","name":"existing","prefix":"p1","permissions":"read"},{"id":"id2","name":"newtoken","prefix":"p2","permissions":"read"}]""":
                    """[{"id":"id1","name":"existing","prefix":"p1","permissions":"read"}]""";
            else if(first=="POST /server/admin/api/tokens HTTP/1.1")
            {
                Require(body.Contains("\"name\":\"newtoken\"")&&body.Contains("\"permissions\":\"read\""),"Wrong token create.");
                tokenCreated=true;mutations.Enqueue("create-token");
                result="""{"id":"id2","name":"newtoken","prefix":"p2","permissions":"read","token":"created-secret-token"}""";
            }
            else if(first=="DELETE /server/admin/api/tokens/id2 HTTP/1.1")
            {
                tokenCreated=false;failTokenRefresh=true;mutations.Enqueue("revoke-token");result="""{"message":"token revoked"}""";
            }
            else throw new InvalidOperationException("Unexpected server route.");
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(result)}\r\nConnection: close\r\n\r\n{result}"),token);
        }
    }
}
