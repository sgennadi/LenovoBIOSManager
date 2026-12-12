using System.Windows;
namespace LenovoBiosManager.Gui;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DialogLayout.Register();
        ApplyTheme(PreferenceStore.Theme);
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        LenovoBiosManager.Windows.RemoteDomainSession.Clear();
        BiosPasswordSession.ClearAll();
        base.OnExit(e);
    }
    internal static void ApplyTheme(string theme)
    {
#pragma warning disable WPF0001
        Current.ThemeMode=theme switch{"Light"=>ThemeMode.Light,"Dark"=>ThemeMode.Dark,_=>ThemeMode.System};
        AppPalette.Apply();
#pragma warning restore WPF0001
    }
}
