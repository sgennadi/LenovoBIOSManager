using System.Windows;
namespace LenovoBiosManager.Gui;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DialogLayout.Register();
        base.OnStartup(e);
    }
}
