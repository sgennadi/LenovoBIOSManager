using System.Windows;
using System.Windows.Controls;

namespace LenovoBiosManager.Gui;

// A pane owns its operation lifetime; the host never moves a live Window's
// content or shares unsigned pilot evidence with firmware history.
internal abstract class DashboardPane:UserControl
{
    internal bool IsActive{get;private set;}
    internal event Action? ActivityChanged;
    protected Window DialogOwner=>Window.GetWindow(this)??throw new InvalidOperationException("Dashboard not attached.");
    protected void SetActivity(bool value)
    {
        if(IsActive==value)return;
        IsActive=value;ActivityChanged?.Invoke();
    }
    protected static void SetId(DependencyObject element,string id)=>
        System.Windows.Automation.AutomationProperties.SetAutomationId(element,id);
    internal virtual void Shutdown(){}
}

internal abstract class DashboardPaneWindow:Window
{
    protected DashboardPaneWindow(DashboardPane pane,string title,double width,double height,double minWidth,double minHeight)
    {
        Title=title;Width=width;Height=height;MinWidth=minWidth;MinHeight=minHeight;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        Content=pane;
        Closing+=(_,e)=>{if(pane.IsActive)e.Cancel=true;};
        Closed+=(_,_)=>pane.Shutdown();
    }
}

internal sealed class DashboardWorkspace:UserControl
{
    internal FirmwareDashboardView Firmware{get;}=new();
    internal PilotDashboardView Pilot{get;}=new();
    internal DeploymentHealthView Health{get;}=new();
    internal ProfileObservationDashboardView Profiles{get;}=new();
    internal SavedInventoryView Saved{get;}=new();
    internal TabControl Sections{get;}=new();
    private readonly Button clientSetup=new(){Content="Client setup...",Padding=new Thickness(10,5,10,5),Margin=new Thickness(5)};
    internal bool IsActive=>Firmware.IsActive||Pilot.IsActive||Health.IsActive||Profiles.IsActive;
    internal event Action? ActivityChanged;
    internal DashboardWorkspace()
    {
        var infrastructure=new DockPanel();
        clientSetup.HorizontalAlignment=HorizontalAlignment.Left;
        UiBrand.IconButton(clientSetup,"\uE713");
        DockPanel.SetDock(clientSetup,Dock.Top);infrastructure.Children.Add(clientSetup);infrastructure.Children.Add(Health);
        Sections.Items.Add(new TabItem{Header="Firmware / history",Content=Firmware});
        Sections.Items.Add(new TabItem{Header="Pilot / acceptance",Content=Pilot});
        Sections.Items.Add(new TabItem{Header="Infrastructure",Content=infrastructure});
        Sections.Items.Add(new TabItem{Header="BIOS profiles",Content=Profiles});
        Sections.Items.Add(new TabItem{Header="Saved inventory",Content=Saved});
        Sections.SelectedIndex=0;
        System.Windows.Automation.AutomationProperties.SetAutomationId(Sections,"DashboardSections");
        Content=Sections;
        foreach(var pane in new DashboardPane[]{Firmware,Pilot,Health,Profiles})pane.ActivityChanged+=OnActivityChanged;
        clientSetup.Click+=(_,_)=>{
            if(IsActive||!IsEnabled)return;
            new FirmwareClientSetupWindow(){Owner=Window.GetWindow(this)}.ShowDialog();
        };
    }
    private void OnActivityChanged()
    {
        bool idle=!IsActive;
        // Keep Cancel and diagnostics reachable; prevent concurrent imports
        // or leaving an in-flight operation on another tab.
        foreach(TabItem item in Sections.Items)
            item.IsEnabled=idle||ReferenceEquals(item,Sections.SelectedItem);
        clientSetup.IsEnabled=idle;
        ActivityChanged?.Invoke();
    }
    internal void Shutdown()
    {Firmware.Shutdown();Pilot.Shutdown();Health.Shutdown();Profiles.Shutdown();Saved.Shutdown();}
}
