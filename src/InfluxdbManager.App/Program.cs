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
            try { using var icon=ManagerApplication.LoadIcon(); if(icon.Width!=256||icon.Height!=256)throw new InvalidDataException("Invalid application icon."); FoundationSmoke.Verify(); ConnectionUiSmoke.Verify(); ConnectionUiSmoke.VerifyDiskExport(); ConnectionUiSmoke.VerifyLargeLogicalResult(); ConnectionUiSmoke.VerifyManagement(); ConnectionUiSmoke.VerifyAdvancedManagement(); ConnectionUiSmoke.VerifyServerManagement(); ConnectionUiSmoke.VerifyManagementEntryLayout(); ConnectionUiSmoke.VerifyMetadataPaging(); ConnectionUiSmoke.VerifyWriteAndConfiguration(); ConnectionUiSmoke.VerifyEditorAndResults(); ConnectionUiSmoke.VerifyWorkbenchLayout(); ConnectionUiSmoke.VerifyTreeBranches(); ConnectionUiSmoke.VerifyConnectionDialogs(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        return AwAppBuilder.Create().Run<ManagerApplication>(args);
    }
}

public sealed class ManagerApplication : Application
{
    internal static string VersionLabel=>"v"+(typeof(ManagerApplication).Assembly.GetName().Version?.ToString(3)??"未知");
    internal static AwAUI.Graphics.Bitmap LoadIcon()
    {
        using var stream=typeof(ManagerApplication).Assembly.GetManifestResourceStream("InfluxdbManager.AppIcon.png")
            ?? throw new InvalidDataException("Application icon missing.");
        using var bytes=new MemoryStream();
        stream.CopyTo(bytes);
        return AwAUI.Imaging.PngCodec.Decode(bytes.ToArray());
    }
    // The WindowOptions retains the bitmap reference for the lifetime of the desktop window.

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is DesktopApplicationLifetime desktop)
            desktop.MainWindow = new Window(new WindowOptions
            {
                Title = "InfluxdbManager", Icon = LoadIcon(),
                Size = new Size(1280, 800), MinWidth=920, MinHeight=660
            })
            {
                Content = new MainPage()
            };
    }
}
