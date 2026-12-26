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
            try { FoundationSmoke.Verify(); ConnectionUiSmoke.Verify(); ConnectionUiSmoke.VerifyDiskExport(); ConnectionUiSmoke.VerifyLargeLogicalResult(); ConnectionUiSmoke.VerifyManagement(); ConnectionUiSmoke.VerifyAdvancedManagement(); ConnectionUiSmoke.VerifyServerManagement(); ConnectionUiSmoke.VerifyWriteAndConfiguration(); ConnectionUiSmoke.VerifyEditorAndResults(); ConnectionUiSmoke.VerifyWorkbenchLayout(); ConnectionUiSmoke.VerifyConnectionDialogs(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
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
                Size = new Size(1280, 800), MinWidth=920, MinHeight=660
            })
            {
                Content = new MainPage()
            };
    }
}
