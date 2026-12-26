using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using InfluxdbManager.Core;

namespace InfluxdbManager.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
        {
            try { FoundationSmoke.Verify(); return 0; }
            catch { return 1; }
        }
        return AwAppBuilder.Create().Run<ManagerApplication>(args);
    }
}

public sealed class ManagerApplication : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is DesktopApplicationLifetime desktop)
            desktop.MainWindow = new Window(new WindowOptions
            {
                Title = "InfluxdbManager",
                Size = new Size(1120, 740)
            })
            {
                Content = new MainPage()
            };
    }
}

internal sealed class MainPage : Component
{
    protected override string? GlobalStyleSheet => """
        .page { width: 100%; height: 100%; display: flex; flex-direction: column; padding: 32px; gap: 16px; background-color: var(--aw-bg); color: var(--aw-text); }
        .title { font-size: 28px; font-weight: 600; }
        .note { font-size: 14px; color: var(--aw-text-muted); }
        .panel { padding: 24px; border: 1px solid var(--aw-border); border-radius: 10px; background-color: var(--aw-surface); display: flex; flex-direction: column; gap: 12px; }
        """;

    protected override Node Build() => new Div
    {
        Class = "page",
        Children =
        [
            new Text("InfluxdbManager") { Class = "title" },
            new Text("InfluxDB 1.x / MiniInflux · .NET 10 · AwAUI") { Class = "note" },
            new Div
            {
                Class = "panel",
                Children =
                [
                    new Text("迁移工程初始化"),
                    new Text("当前为基础工程，连接管理、查询和管理功能将在后续阶段逐项实现。") { Class = "note" }
                ]
            }
        ]
    };
}
