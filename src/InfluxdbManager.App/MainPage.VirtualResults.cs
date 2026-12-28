using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal sealed partial class MainPage
{
    // The entire *logical* page owns the scroll extent. Only the viewport-sized
    // range is realized; raw pages retain exact identity for copy/selection/export.
    private const int ResultRowHeight=28;
    private readonly ScrollController _resultScroll=new(){ScrollAnchoring=false,ScrollbarWidth=ScrollbarWidth.None};
    private bool _syncingScroll,_scrollReading;
    private readonly State<float> _resultViewportWidth=new(0);
    private readonly State<int> _resultRenderRows=new(RowWindow);
    private void ObserveResultViewport(UIRoot root)
    {
        if(_result.Value is null||_metadataView.Value is not null)return;
        var viewport=_resultScroll.ViewportSize;
        float width=viewport.Width;
        if(viewport.Height>0)
        {
            int rows=Math.Clamp((int)Math.Ceiling(viewport.Height/ResultRowHeight)+3,RowWindow,128);
            if(rows!=_resultRenderRows.Value)_resultRenderRows.Value=rows;
        }
        if(width>0&&Math.Abs(_resultViewportWidth.Value-width)>0.5f)_resultViewportWidth.Value=width;
    }
    private long _scrollSyncVersion;
    private long? _pendingScrollRow;
    private int RenderWindow=>_resultRenderRows.Value;
    private readonly record struct VisibleResultRow(int Batch,int Row,long Number,QueryResultPage Page);

    private QueryResultPage? GetResultPage(int index)
    {
        if(_active.Value is {Cache:not null} disk)
            return disk.Decoded.TryGetValue(index,out var chunk)?chunk.Page:null;
        if(_streamPages.Value.Count>0)return (uint)index<(uint)_streamPages.Value.Count?_streamPages.Value[index].Page:null;
        return index==0?_result.Value:null;
    }

    private List<VisibleResultRow> VisibleResultRows()
    {
        var rows=new List<VisibleResultRow>();
        var group=CurrentResultGroup;var index=CurrentResultIndex;
        long end=Math.Min(LogicalPageEnd,DisplayedRowStart+RenderWindow);
        for(long n=DisplayedRowStart;n<end;n++)
        {
            var at=group is null?(CurrentBatch,checked((int)n)):group.LocateRow(n);
            var page=GetResultPage(at.Item1);if(page is null)break;
            int row=DisplayRow(page,at.Item2);
            long number=(index is null?0:index.Page(at.Item1).RowOffset)+row+1;
            rows.Add(new(at.Item1,row,number,page));
        }
        return rows;
    }

    private static void AddRowSpacer(List<Node> grid,long count)
    {
        if(count<=0)return;
        long height=count*ResultRowHeight;
        grid.Add(new Div{AriaHidden=true,Style=$"height:{height}px;min-height:{height}px;flex-shrink:0;"});
    }

    private bool HasDecodedWindow(WorkspaceSession session,long row)
    {
        if(CurrentResultGroup is not {} group)return false;
        long end=Math.Min(group.RowCount,Math.Min((row/_resultPageSize.Value+1)*_resultPageSize.Value,row+RenderWindow));
        for(long n=row;n<end;)
        {
            var location=group.LocateRow(n);
            if(!session.Decoded.TryGetValue(location.PhysicalIndex,out var chunk))return false;
            n+=Math.Max(1,chunk.Page.RowCount-location.LocalRow);
        }
        return true;
    }

    private static async Task<IReadOnlyDictionary<int,QueryStreamChunk>> DecodeWindowAsync(QueryResultSpool cache,int index,int row,
        IReadOnlyDictionary<int,QueryStreamChunk>? existing,CancellationToken token)
    {
        var pages=new Dictionary<int,QueryStreamChunk>();
        var position=cache.ResultSets.Page(index);var group=cache.ResultSets.Groups[position.GroupIndex];
        long chars=0,cells=0,available=0;
        for(int i=position.PageIndex;i<group.Pages.Count&&pages.Count<128;i++)
        {
            int physical=group.Pages[i];
            var chunk=existing is not null&&existing.TryGetValue(physical,out var old)?old:await cache.ReadPageAsync(physical,token).ConfigureAwait(false);
            long nextCells=(long)chunk.Page.RowCount*chunk.Page.Columns.Count;
            if(pages.Count>0&&(chars+chunk.TextLength>8L*1024*1024||cells+nextCells>150000))break;
            pages.Add(physical,chunk);chars+=chunk.TextLength;cells+=nextCells;
            available+=chunk.Page.RowCount-(physical==index?row:0);
            // At least one adjacent chunk for normal 200-row responses. Tiny
            // chunks are read until a full virtual window is ready, with hard caps.
            if(pages.Count>=2&&available>=128)break;
        }
        return pages;
    }

    // Stable column widths sampled once per result group/time mode; retain the
    // full horizontal extent with spacers while realizing only visible columns.
    private sealed record ResultColumnLayout(object Identity,ResultTimeMode Mode,int[] Starts);
    private (int Start,int End,ResultColumnLayout Layout) VisibleResultColumns(QueryResultPage page)
    {
        object identity=(object?)CurrentResultGroup??page;
        var tab=_active.Value!.Tab;var mode=tab.TimeMode??_settings.Value.TimeMode;
        var layout=tab.ColumnLayout;
        if(layout is null||!ReferenceEquals(layout.Identity,identity)||layout.Mode!=mode)
        {
            var starts=new int[page.Columns.Count+1];
            for(int c=0;c<page.Columns.Count;c++)starts[c+1]=starts[c]+ResultColumnWidth(page,c);
            tab.ColumnLayout=layout=new(identity,mode,starts);
        }
        int first=0,end=page.Columns.Count;
        double width=_resultViewportWidth.Value;
        if(width<=0&&page.Columns.Count>16)width=1280;
        if(width>0)
        {
            double left=Math.Max(0,_columnOffset.Value-64),right=_columnOffset.Value+width+200;
            while(first<end&&layout.Starts[first+1]<left)first++;
            first=Math.Max(0,first-1);
            end=first;
            while(end<page.Columns.Count&&layout.Starts[end]<right)end++;
            end=Math.Min(page.Columns.Count,Math.Max(first+1,end));
        }
        return(first,end,layout);
    }
    private static void AddColumnSpacer(List<Node> row,int width)
    {
        if(width>0)row.Add(new Div{AriaHidden=true,Style=$"width:{width}px;min-width:{width}px;flex-shrink:0;"});
    }
    private void SyncResultScroll()
    {
        if(Root is not {} root||_result.Value is null)return;
        long version=++_scrollSyncVersion;long start=DisplayedRowStart;long pageStart=LogicalPageStart;double x=_columnOffset.Value;
        _syncingScroll=true;
        root.RequestAfterLayout(()=>
        {
            if(version!=_scrollSyncVersion)return;
            try
            {
                if(_result.Value is not null&&start==DisplayedRowStart&&pageStart==LogicalPageStart&&_resultScroll.ViewportSize.Height>0)
                    {_resultScroll.JumpTo(x,(start-pageStart)*ResultRowHeight);_columnOffset.Value=_resultScroll.OffsetX;}
            }
            finally{_syncingScroll=false;}
            if(!_busy.Value&&_resultScroll.ViewportSize.Height>0&&_resultScroll.MaxOffset.Y>0)
                HandleResultScroll(_resultScroll.OffsetY);
        });
    }

    private void OnResultScroll(ScrollEvent e)
    {
        if(!ReferenceEquals(e.Controller,_resultScroll)||_syncingScroll||_metadataView.Value is not null)return;
        if(Math.Abs(_columnOffset.Value-e.Offset.X)>0.25)_columnOffset.Value=e.Offset.X;
        if(Math.Abs(e.Delta.Y)>=0.5)HandleResultScroll(e.Offset.Y);
    }
    private void HandleResultScroll(double y)
    {
        if(_syncingScroll||_result.Value is null||_metadataView.Value is not null||TotalResultRows==0)return;
        long row=Math.Min(LogicalPageEnd-1,LogicalPageStart+Math.Max(0,(long)Math.Floor(y/ResultRowHeight)));
        if(_busy.Value)
        {
            // The thumb can return to the currently displayed row before disk I/O settles.
            if(_scrollReading)_pendingScrollRow=row;
            else if(row!=DisplayedRowStart)SyncResultScroll();
            return;
        }
        if(row!=DisplayedRowStart)JumpResultRow(row,true);
    }
}
