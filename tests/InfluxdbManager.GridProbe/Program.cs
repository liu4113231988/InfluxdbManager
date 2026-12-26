using AwAUI;
using System.Diagnostics;
using AwAUI.Controls.DataGrid;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using InfluxdbManager.Core;
using System.Text.Json;

namespace InfluxdbManager.GridProbe;

internal static class Program
{
    private static void Main()
    {
        VerifyBoundedPage();
        VerifyVirtualization(100_000);
        VerifyVirtualization(1_000_000);
        VerifyLastMillionRowPage();
        Console.WriteLine("PASS: explicit AOT column delegates, dynamic row values, bounded pages, empty header, horizontal and vertical virtualization (million-row raw extent diagnostic above).");
    }

    private static DataGrid MakeGrid(IEnumerable<int> rows, int n, Func<int, int, object?> value, Func<int, string>? header = null)
    {
        var grid = new DataGrid
        {
            Style = "width:800px;height:500px;",
            ItemsSource = rows,
            IsReadOnly = true,
            CanUserSortColumns = false,
            RowHeight = 25,
            HeaderHeight = 30,
            Overscan = 0
        };
        for (int i = 0; i < n; i++)
        {
            int col = i;
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = header?.Invoke(i) ?? $"字段 {i + 1}",
                Width = DataGridLength.Pixel(95),
                IsReadOnly = true,
                CanUserSort = false,
                ValueGetter = item => value((int)item!, col)
            });
        }
        return grid;
    }

    private static UIRoot Mount(DataGrid grid)
    {
        var root = new UIRoot();
        var pipeline = new RenderPipeline(new TestTextEngine());
        root.Pipeline = pipeline;
        pipeline.SetViewport(new Size(800, 600), 1);
        root.Mount(grid);
        root.RunUntilIdle();
        return root;
    }

    private static IEnumerable<Element> Walk(Element element)
    {
        yield return element;
        foreach (var child in element.Children)
            foreach (var descendant in Walk(child)) yield return descendant;
    }

    private static Element GridRoot(UIRoot root) => Walk(root.RootElement).Single(x => x.GetAttribute("role") == "grid");
    private static Element[] Rows(UIRoot root) => Walk(root.RootElement).Where(x => x.GetAttribute("part") == "row").ToArray();
    private static Element[] Cells(UIRoot root) => Walk(root.RootElement).Where(x => x.GetAttribute("role") == "gridcell").ToArray();

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void VerifyVirtualization(int count)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long before = GC.GetTotalMemory(false);
        var sw = Stopwatch.StartNew();
        var grid = MakeGrid(Enumerable.Range(0, count), 20, (row, col) => $"{row}:{col + 1}");
        var root = Mount(grid);
        var elapsed = sw.Elapsed.TotalMilliseconds;
        try
        {
            Require(grid.RowCount == count, "source count");
            var rows = Rows(root);
            var cells = Cells(root);
            Require(rows.Length is > 0 and <= 24 && cells.Length <= 250, "Initial visible grid bounds.");
            Require(rows.Any(r => r.GetAttribute("aria-rowindex") == "2"), "First row missing.");
            Require(!cells.Any(c => c.GetAttribute("aria-colindex") == "20"), "Horizontal virtualization missing.");
            var scroll = GridRoot(root).ScrollController ?? throw new Exception("No scroll controller.");
            sw.Restart();
            scroll.JumpTo(new Point(scroll.MaxOffset.X, scroll.MaxOffset.Y));
            root.RunFrame();
            root.RunUntilIdle();
            var jump = sw.Elapsed.TotalMilliseconds;
            rows = Rows(root);
            cells = Cells(root);
            int reachedIndex = rows.Max(r => int.Parse(r.GetAttribute("aria-rowindex")!) - 2);
            if (count == 100_000) Require(reachedIndex == count - 1, "100k last row missing.");
            Require(reachedIndex > 0 && reachedIndex < count, "Invalid reached row.");
            Require(cells.Any(c => c.GetAttribute("aria-colindex") == "20" && c.TextContent == $"{reachedIndex}:20"), "Last visible cell incorrect.");
            Require(rows.Length <= 24 && cells.Length <= 250, "Final visible grid bounds.");
            var lastRow = rows.Single(r => r.GetAttribute("aria-rowindex") == (reachedIndex + 2).ToString());
            var lastCell = Walk(lastRow).Single(c => c.GetAttribute("aria-colindex") == "20" && c.GetAttribute("role") == "gridcell");
            root.Input.Click(lastCell);
            root.RunUntilIdle();
            Require(grid.CurrentRowIndex == reachedIndex && grid.CurrentColumnIndex == 19, "Selection did not follow row/column.");
            Require(!Walk(root.RootElement).Any(e => e is InputElement), "Read-only cell created input.");
            long residentDelta = GC.GetTotalMemory(true) - before;
            // Regression guard only, not a production memory target. DataGrid still snapshots the entire enumerable.
            Require(residentDelta < 256L * 1024 * 1024, "Synthetic grid retained too much managed memory.");
            Console.WriteLine($"rows={count}, mount_ms={elapsed:F1}, jump_ms={jump:F1}, reachable_last_row={reachedIndex + 1}, scrollbar_max_y={scroll.MaxOffset.Y}, visible_rows={rows.Length}, visible_cells={cells.Length}, managed_delta_bytes={residentDelta}");
        }
        finally { root.Unmount(); }
    }

    private static void VerifyLastMillionRowPage()
    {
        var page = new QueryResultPage(["time", "value"], Enumerable.Range(999_000, 1000)
            .Select(i => (IReadOnlyList<ResultValue>)[new(ResultValueKind.Number, i.ToString()), new(ResultValueKind.Number, (i + 1).ToString())]));
        var root = Mount(MakeGrid(Enumerable.Range(0, page.RowCount), page.Columns.Count, (r,c) => page.GetValue(r,c).DisplayText(), i => page.Columns[i]));
        try
        {
            var scroll = GridRoot(root).ScrollController ?? throw new Exception("No scroll controller.");
            scroll.JumpTo(new Point(scroll.MaxOffset.X, scroll.MaxOffset.Y));
            root.RunFrame();
            root.RunUntilIdle();
            Require(Cells(root).Any(x => x.TextContent == "1000000"), "Millionth row not reachable in bounded final page.");
            Console.WriteLine("PASS: last 1000-row page reaches logical row 1,000,000 without a million-row visual extent.");
        }
        finally { root.Unmount(); }
    }

    private static void VerifyBoundedPage()
    {
        using var doc = JsonDocument.Parse("""[9223372036854775807,"中文\n文本",null,true,1.25e+30]""");
        var row = doc.RootElement.EnumerateArray().Select(ResultValue.FromJson).ToArray();
        var page = new QueryResultPage(["值", "值", "空值", "布尔", "指数", "缺失"], [row]);
        Require(page.GetValue(0, 0).Value == "9223372036854775807", "Int64 lost precision.");
        Require(page.GetValue(0, 1).Value == "中文\n文本" && page.GetValue(0, 1).DisplayText() == "中文 文本", "Raw value changed.");
        Require(page.GetValue(0, 2).Kind == ResultValueKind.Null && page.GetValue(0, 5).Kind == ResultValueKind.Missing, "Null/missing confused.");
        Require(page.GetValue(0, 4).Value == "1.25e+30", "Numeric lexeme changed.");
        row[0] = new(ResultValueKind.String, "modified");
        Require(page.GetValue(0, 0).Value == "9223372036854775807", "Page not immutable.");
        try { _ = new QueryResultPage(["a"], Enumerable.Repeat<IReadOnlyList<ResultValue>>([new(ResultValueKind.Number, "1")], 1001)); throw new Exception("Row cap bypassed."); }
        catch (InvalidDataException) { }
        try { _ = new QueryResultPage(["a"], [[new(ResultValueKind.String, new string('x', QueryResultPage.MaxTextChars))]]); throw new Exception("Character cap bypassed."); }
        catch (InvalidDataException) { }
        var root = Mount(MakeGrid(Enumerable.Range(0, page.RowCount), page.Columns.Count, (r,c) => page.GetValue(r,c).DisplayText(), i => page.Columns[i]));
        try
        {
            Require(Cells(root).Any(x => x.TextContent == "9223372036854775807"), "Grid number changed.");
            Require(Cells(root).Any(x => x.TextContent == "NULL"), "Grid null missing.");
            Require(Cells(root).Any(x => x.TextContent == "(缺失)"), "Grid missing value missing.");
        }
        finally { root.Unmount(); }
        var empty = new QueryResultPage(["中文字段名", "empty"], []);
        var emptyRoot = Mount(MakeGrid([], empty.Columns.Count, (_, _) => "", i => empty.Columns[i]));
        try
        {
            Require(Rows(emptyRoot).Length == 0, "Empty grid has rows.");
            Require(Walk(emptyRoot.RootElement).Any(x => x.GetAttribute("role") == "columnheader" && x.TextContent == "中文字段名"), "Missing empty header.");
        }
        finally { emptyRoot.Unmount(); }
    }
}
