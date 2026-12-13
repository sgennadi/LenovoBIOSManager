using System.Windows;
namespace LenovoBiosManager.Gui;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DialogLayout.Register();
        ApplyTheme(PreferenceStore.Theme);
        SystemParameters.StaticPropertyChanged+=SystemAppearanceChanged;
        base.OnStartup(e);
        var window=new MainWindow();
        MainWindow=window;
        window.ShowStartupCredentials();
        window.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged-=SystemAppearanceChanged;
        LenovoBiosManager.Windows.RemoteDomainSession.Clear();
        BiosPasswordSession.ClearAll();
        base.OnExit(e);
    }
    private static void SystemAppearanceChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(Current?.Dispatcher is { } dispatcher&&!dispatcher.HasShutdownStarted)
            dispatcher.BeginInvoke(new Action(()=>AccentPalette.Apply(Current.Resources,PreferenceStore.Theme)));
    }
    internal static void ApplyTheme(string theme)
    {
#pragma warning disable WPF0001
        Current.ThemeMode=theme switch{"Light"=>ThemeMode.Light,"Dark"=>ThemeMode.Dark,_=>ThemeMode.System};
        AccentPalette.Apply(Current.Resources,theme);
#pragma warning restore WPF0001
    }
}
