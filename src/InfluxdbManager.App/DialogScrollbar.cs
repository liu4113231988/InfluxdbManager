using System.Globalization;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace InfluxdbManager.App;

/// <summary>Explicit modal scrollbar rail. The native scroll controller still handles
/// wheel, keyboard and content metrics. The rail captures the pointer directly,
/// avoiding modal hit-testing of overlay scrollbar strips.</summary>
internal sealed partial class DialogScrollbar : Component
{
    public string TrackId {get;set;}="dialog-scrollbar";
    public ScrollController Controller {get;set;}=null!;
    private readonly Ref<Element> _rail=new();
    private readonly State<(float Track,float Thumb,float Max)> _metrics=new((0,0,0));
    private PointerDragSession<float> _drag;
    private UIRoot? _root;
    protected override bool PropsEqual(Component other)=>other is DialogScrollbar v&&v.TrackId==TrackId&&ReferenceEquals(v.Controller,Controller);
    protected override void AdoptProps(Component other){var v=(DialogScrollbar)other;TrackId=v.TrackId;Controller=v.Controller;}
    protected override void OnMount(){if(Root is{} root){_root=root;root.LayoutCompleted+=Measure;Measure(root);}}
    protected override void OnUnmount(){_drag.End();if(_root is{} root)root.LayoutCompleted-=Measure;_root=null;}

    private void Measure(UIRoot root)
    {
        float track=_rail.Current?.BoundingRect.Height??0;
        float max=Controller.MaxOffset.Y,viewport=Controller.ViewportSize.Height;
        float thumb=track>0&&max>0&&viewport>0?Math.Clamp(track*viewport/(viewport+max),Math.Min(20,track),track):track;
        var next=(track,thumb,max);
        if(next!=_metrics.Value)_metrics.Value=next;
    }
    private float ThumbTop((float Track,float Thumb,float Max) m)=>
        m.Max>0?(float)(Math.Clamp(Controller.OffsetY/m.Max,0,1)*(m.Track-m.Thumb)):0;
    private void Down(PointerEvent e)
    {
        var m=_metrics.Value;
        if(m.Max<=0||m.Track<=m.Thumb||e.PointerType==PointerType.Mouse&&e.Button!=PointerButtons.Left||e.CurrentTarget is not{} rail)return;
        float y=e.Position.Y-rail.GetBoundingClientRect().Y,top=ThumbTop(m);
        float grab=y>=top&&y<=top+m.Thumb?y-top:m.Thumb/2;
        e.PreventDefault();e.StopPropagation();_drag.Begin(rail,e,grab);Move(e);
    }
    private void Move(PointerEvent e)
    {
        if(!_drag.IsActiveFor(e)||_rail.Current is not{} rail)return;
        var m=_metrics.Value;
        if(m.Max>0&&m.Track>m.Thumb)
            Controller.JumpTo(0,Math.Clamp((e.Position.Y-rail.GetBoundingClientRect().Y-_drag.State)/(m.Track-m.Thumb),0,1)*m.Max);
        e.PreventDefault();e.StopPropagation();
    }
    private void KeyDown(KeyEvent e)
    {
        var offset=Controller.OffsetY;
        double? next=e.Key switch
        {
            "ArrowUp"=>offset-32,"ArrowDown"=>offset+32,
            "PageUp"=>offset-Controller.ViewportSize.Height,"PageDown"=>offset+Controller.ViewportSize.Height,
            "Home"=>0,"End"=>Controller.MaxOffset.Y,_=>null
        };
        if(next is null)return;
        e.PreventDefault();Controller.JumpTo(0,Math.Clamp(next.Value,0,Controller.MaxOffset.Y));
    }
    protected override Node Build()
    {
        var m=_metrics.Value;var offset=Controller.ReactiveOffsetY;
        float top=m.Max>0?(float)(Math.Clamp(offset/m.Max,0,1)*(m.Track-m.Thumb)):0;
        string Px(float v)=>v.ToString("0.##",CultureInfo.InvariantCulture)+"px";
        return new Div{Id=TrackId,Class=m.Max>0?"dialog-scroll-rail scroll-active":"dialog-scroll-rail",Ref=_rail,
            AriaLabel="垂直滚动条",TabIndex=m.Max>0?0:-1,
            Attributes={["role"]="scrollbar",["aria-orientation"]="vertical",["aria-valuemin"]="0",["aria-valuemax"]=m.Max.ToString("0",CultureInfo.InvariantCulture),["aria-valuenow"]=offset.ToString("0",CultureInfo.InvariantCulture)},
            OnPointerDown=Down,OnPointerMove=Move,OnPointerUp=e=>_drag.EndIfMatches(e),OnPointerCancel=_=>_drag.End(),OnKeyDown=KeyDown,
            OnWheel=e=>{if(Controller.MaxOffset.Y>0){e.PreventDefault();Controller.JumpTo(0,Controller.OffsetY+e.DeltaY);}},
            Children=m.Max>0?[new Div{Id=TrackId+"-thumb",Class="dialog-scroll-thumb",Style=$"top:{Px(top)};height:{Px(m.Thumb)};"}]:[]};
    }
}

internal sealed partial class MainPage
{
    private static ScrollController DialogController()=>new(){ScrollbarWidth=ScrollbarWidth.None};
    private readonly ScrollController _managementDialogScroll=DialogController(),_connectionListScroll=DialogController(),
        _connectionEditScroll=DialogController(),_deleteDialogScroll=DialogController(),
        _dialogAccountScroll=DialogController(),_dialogCqScroll=DialogController(),_dialogSeriesScroll=new(){ScrollbarWidth=ScrollbarWidth.None,ScrollAnchoring=false},_dialogPreviewScroll=DialogController();
    private static Node DialogScroll(Div content,ScrollController controller,string id,float? minimumHeight=null)
    {
        content.ScrollController=controller;
        // Nested result lists reserve a small scrollable area when the form is
        // crowded, then grow into any spare height as the dialog is resized.
        // The outer form remains scrollable when its other controls do not fit.
        string? style=minimumHeight is{} h?$"flex:1 0 {h.ToString(CultureInfo.InvariantCulture)}px;min-height:{h.ToString(CultureInfo.InvariantCulture)}px;":null;
        return new Div{Class=minimumHeight is null?"dialog-scroll-host":"dialog-scroll-host dialog-scroll-fill",Style=style??"",Children=[content,new DialogScrollbar{TrackId=id,Controller=controller}]};
    }
}
