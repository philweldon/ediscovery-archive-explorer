using System.Windows;
using System.Windows.Media;
using ArmExplorer.Core;
namespace ArmExplorer.App;
public partial class App : Application
{
    public static Catalog Cat; public static Shell Shell;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e); string root = null; for (int i = 0; i + 1 < e.Args.Length; i++) if (e.Args[i] == "--data") root = e.Args[i + 1];
        Cat = new Catalog(root); DispatcherUnhandledException += (_, x) => { x.Handled = true; Report(x.Exception); }; TaskScheduler.UnobservedTaskException += (_, x) => { x.SetObserved(); Cat.Log("Background: " + x.Exception.InnerException?.Message); };
        Theme(Cat.Settings.Dark); Shell = new Shell(); MainWindow = Shell; Shell.Show();
    }
    public static void Report(Exception x) { while (x is AggregateException { InnerException: { } i }) x = i; if (x is OperationCanceledException) return; Cat.Log("Error: " + x); MessageBox.Show(x.Message, "eDiscovery Archive Explorer", MessageBoxButton.OK, MessageBoxImage.Warning); }
    public static void Theme(bool dark)
    {
        var p = dark ? new Dictionary<string, string> { ["Bg"] = "#17191B", ["Panel"] = "#1E2123", ["Alt"] = "#22262A", ["Hover"] = "#2A2F33", ["Sel"] = "#23444C", ["Head"] = "#282C30", ["Input"] = "#141618", ["Ctl"] = "#2A2E32", ["Fg"] = "#E7E9EA", ["Fg2"] = "#A5ACB1", ["Line"] = "#32373B", ["Line2"] = "#41474C", ["Line3"] = "#6B747B", ["Accent"] = "#5DB6C6", ["AccentText"] = "#7CC8D5", ["OnAccent"] = "#0D2227", ["NavBg"] = "#101214", ["NavFg"] = "#C3C9CD", ["NavOn"] = "#FFFFFF", ["NavHover"] = "#1D2124", ["NavSel"] = "#25424A", ["Good"] = "#7CC492", ["Warn"] = "#E5B567", ["Bad"] = "#F0908A" }
            : new() { ["Bg"] = "#F3F4F4", ["Panel"] = "#FFFFFF", ["Alt"] = "#F8F9F9", ["Hover"] = "#EDF1F2", ["Sel"] = "#D3E6EA", ["Head"] = "#E9ECED", ["Input"] = "#FFFFFF", ["Ctl"] = "#FFFFFF", ["Fg"] = "#1C2124", ["Fg2"] = "#566067", ["Line"] = "#D9DDDF", ["Line2"] = "#C4CACD", ["Line3"] = "#8E989E", ["Accent"] = "#186578", ["AccentText"] = "#135566", ["OnAccent"] = "#FFFFFF", ["NavBg"] = "#1F2A2E", ["NavFg"] = "#C9D2D5", ["NavOn"] = "#FFFFFF", ["NavHover"] = "#2A373C", ["NavSel"] = "#35525B", ["Good"] = "#226B3C", ["Warn"] = "#8A5A00", ["Bad"] = "#A8322B" };
        foreach (var (k, v) in p) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(v)); b.Freeze(); Current.Resources[k] = b; }
    }
}
