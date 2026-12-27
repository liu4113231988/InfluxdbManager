using AwAUI;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.Controls;
using AwAUI.Svg;
using AwAUI.UI;
using ButtonCtl=AwAUI.Controls.Button;

namespace InfluxdbManager.App;

/// <summary>Shared modal frame, using AwAUI's focus trap and outside-input lock.
/// Place the frame using untransformed viewport coordinates so scrollbar and drag
/// hit tests use the same geometry as the painted surface.</summary>
internal sealed partial class ResizableDialog : Component
{
    public string DialogId {get;set;}="dialog";
    public string Title {get;set;}="";
    public bool Open {get;set;}=true;
    public bool CanClose {get;set;}=true;
    public Action? CloseRequested {get;set;}
    public string? CloseId {get;set;}
    public NodeList? Children {get;set;}
    public float DefaultWidth {get;set;}=720;
    public float DefaultHeight {get;set;}=640;

    private readonly State<Size> _viewport=new(new Size(1280,800));
    private readonly State<Size?> _requested=new((Size?)null);
    private readonly State<bool> _maximized=new(false);
    private PointerDragSession<Size> _drag;
    private Element? _previousFocus;
    private UIRoot? _mountedRoot;

    // The app intentionally disables AwAUI markup/source generation. Adopt
    // properties explicitly so the live component keeps drag/size state while
    // parent updates replace its visible content and close callback.
    protected override bool PropsEqual(Component other)=>false;
    protected override void AdoptProps(Component other)
    {
        var value=(ResizableDialog)other;
        DialogId=value.DialogId;Title=value.Title;Open=value.Open;CanClose=value.CanClose;
        CloseRequested=value.CloseRequested;CloseId=value.CloseId;Children=value.Children;
        DefaultWidth=value.DefaultWidth;DefaultHeight=value.DefaultHeight;
    }

    protected override void OnMount()
    {
        if(Root is{} root){_mountedRoot=root;root.LayoutCompleted+=ObserveViewport;ObserveViewport(root);}
    }
    protected override void OnUnmount()
    {
        _drag.End();
        if(_mountedRoot is{} root)root.LayoutCompleted-=ObserveViewport;_mountedRoot=null;
    }
    private void ObserveViewport(UIRoot root)
    {
        var v=root.ViewportSize;
        if(v.Width>0&&v.Height>0&&v!=_viewport.Value)_viewport.Value=v;
    }
    private Size Available()
    {
        var v=_viewport.Value;
        return new Size(Math.Max(1,v.Width-24),Math.Max(1,v.Height-24));
    }
    private Size Clamp(Size size)
    {
        var max=Available();
        return new Size(Math.Clamp(size.Width,Math.Min(340,max.Width),max.Width),
            Math.Clamp(size.Height,Math.Min(220,max.Height),max.Height));
    }
    private Size CurrentSize()=>_maximized.Value?Available():Clamp(_requested.Value??new Size(DefaultWidth,DefaultHeight));
    private static string Px(float n)=>n.ToString("0.##",CultureInfo.InvariantCulture)+"px";
    private void BeginResize(PointerEvent e)
    {
        if(e.PointerType==PointerType.Mouse&&e.Button!=PointerButtons.Left||e.CurrentTarget is not{} grip)return;
        var size=CurrentSize();_maximized.Value=false;_requested.Value=size;
        e.PreventDefault();e.StopPropagation();_drag.Begin(grip,e,size);
    }
    private void MoveResize(PointerEvent e,bool horizontal,bool vertical)
    {
        if(!_drag.IsActiveFor(e))return;
        // The modal remains centered, so its edge moves by half the size delta.
        var before=_drag.State;var start=_drag.StartPosition;
        _requested.Value=Clamp(new Size(before.Width+(horizontal?2*(e.Position.X-start.X):0),
            before.Height+(vertical?2*(e.Position.Y-start.Y):0)));
        e.PreventDefault();e.StopPropagation();
    }
    private void ResizeKey(KeyEvent e)
    {
        var size=CurrentSize();float step=e.Modifiers.HasFlag(KeyModifiers.Shift)?64:24;
        Size? next=e.Key switch
        {
            "ArrowLeft"=>new Size(size.Width-step,size.Height),
            "ArrowRight"=>new Size(size.Width+step,size.Height),
            "ArrowUp"=>new Size(size.Width,size.Height-step),
            "ArrowDown"=>new Size(size.Width,size.Height+step),
            _=>null
        };
        if(next is null)return;
        e.PreventDefault();_maximized.Value=false;_requested.Value=Clamp(next.Value);
    }
    private Node Grip(string suffix,string css,bool horizontal,bool vertical,bool keyboard=false)=>new Div
    {
        Id=DialogId+"-resize-"+suffix,Class="dialog-resize-grip "+css,TabIndex=keyboard?0:-1,
        AriaLabel="调整弹窗大小",OnPointerDown=BeginResize,OnPointerMove=e=>MoveResize(e,horizontal,vertical),
        OnPointerUp=e=>_drag.EndIfMatches(e),OnPointerCancel=_=>_drag.End(),OnKeyDown=keyboard?ResizeKey:null,
        Children=keyboard?[new Text("◢"){Class="dialog-resize-symbol"}]:[]
    };
    private static readonly SvgDocument MaximizeGlyph=SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16' fill='none' stroke='currentColor' stroke-width='1.2'><rect x='3' y='3' width='10' height='10'/></svg>");
    private static readonly SvgDocument RestoreGlyph=SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16' fill='none' stroke='currentColor' stroke-width='1.2'><path d='M6 5V2.5H13.5V10H11'/><rect x='2.5' y='5.5' width='8' height='8'/></svg>");
    private Node BuildSizeButton()
    {
        bool restore=_maximized.Value;string label=restore?"还原弹窗":"最大化弹窗";
        var button=new ButtonCtl{Id=DialogId+"-maximize",Class="dialog-size-button",AriaLabel=label,
            OnClick=_=>{_drag.End();_maximized.Value=!_maximized.Value;},
            Children=[new AwAUI.UI.Svg(restore?RestoreGlyph:MaximizeGlyph){Id=DialogId+(restore?"-restore-glyph":"-maximize-glyph"),Width=15,Height=15,Class="dialog-size-glyph",AriaHidden=true}]};
        return new ToolTip{Content=label,ShowDelay=350,Children=[new Div{Class="toolbar-tip-target",Children=[button]}]};
    }

    protected override Node Build()
    {
        var viewport=_viewport.Value;var size=CurrentSize();
        var style=$"left:{Px((viewport.Width-size.Width)/2)};top:{Px((viewport.Height-size.Height)/2)};width:{Px(size.Width)};height:{Px(size.Height)};";
        return new Div{Id=DialogId,Style="display:contents;",Children=[
            new Dialog.Root{Open=Open,OnOpenChange=open=>{if(!open&&CanClose)CloseRequested?.Invoke();},Children=[
                new Dialog.Portal{Key="portal",Children=[
                    new Dialog.Overlay{Class="app-dialog-overlay",Attributes=new AttributeDictionary{["aria-hidden"]="true"}},
                    new Dialog.Content{Class="app-dialog-frame",Style=style,
                        Attributes=new AttributeDictionary{["aria-label"]=Title},
                        OnPointerDownOutside=e=>e.PreventDefault(),
                        OnEscapeKeyDown=e=>{if(!CanClose)e.PreventDefault();},
                        OnOpenAutoFocus=e=>_previousFocus=e.Container.Root?.FocusManager.FocusedElement,
                        OnCloseAutoFocus=e=>{
                            _drag.End();var previous=_previousFocus;_previousFocus=null;
                            if(previous is{Root:{} root}&&(root.FocusManager.FocusedElement is not null||
                               (previous.IsVisible&&!root.IsPointerBlocked(previous)&&previous.Focus())))e.PreventDefault();
                        },
                        Children=[
                            new Div{Class="app-dialog-header",Children=[
                                new Dialog.Title{Class="app-dialog-title",Children=[Title]},
                                BuildSizeButton(),
                                new ButtonCtl{Id=CloseId??DialogId+"-close",Class="dialog-close-button",AriaLabel="关闭弹窗",IsEnabled=CanClose,
                                    OnClick=_=>{if(CanClose)CloseRequested?.Invoke();},Children=[new Text("×")]}
                            ]},
                            new Div{Class="app-dialog-main",Children=Children??[]},
                            Grip("right","dialog-resize-right",true,false),
                            Grip("bottom","dialog-resize-bottom",false,true),
                            Grip("corner","dialog-resize-corner",true,true,true)
                        ]}
                ]}
            ]}
        ]};
    }
}
