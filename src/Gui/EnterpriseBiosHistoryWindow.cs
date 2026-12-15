using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class EnterpriseBiosHistoryWindow:Window
{
    private const int PageSize=100;
    private readonly EnterpriseInventoryStore store;
    private readonly Guid jobId;
    private readonly string target,ownerKey;
    private readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true,CanUserSortColumns=false};
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)};
    private readonly Button previous=ButtonFor("Previous"),next=ButtonFor("Next"),refresh=ButtonFor("Refresh"),close=ButtonFor("Close");
    private int offset;
    internal EnterpriseBiosHistoryWindow(EnterpriseInventoryStore store,Guid jobId,string target,string ownerKey)
    {
        this.store=store;this.jobId=jobId;this.target=target;this.ownerKey=ownerKey;
        Title="BIOS history | "+UiBrand.Version;Icon=UiBrand.Icon;Width=960;Height=560;MinWidth=580;MinHeight=340;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="BIOS history",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{Text=target,TextWrapping=TextWrapping.Wrap});
        heading.Children.Add(new TextBlock{Text="Saved observations for this AD identity and scope. A version difference is not proof of a successful update.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)});
        heading.Children.Add(summary);root.Children.Add(heading);
        Column("Checked UTC","CheckedUtc",1.8);Column("Computer","Target",1.8);Column("BIOS","Bios",1.2);
        Column("Status","Status",1.2);Column("Manufacturer","Manufacturer",1.0);Column("Model","Model",1.4);
        Column("Settings","Settings",.7);Column("HRESULT","HResult",.9);
        Grid.SetRow(grid,1);root.Children.Add(grid);
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var item in new[]{previous,next,refresh,close})footer.Children.Add(item);
        Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;
        foreach(var (element,id) in new (DependencyObject,string)[]{
            (grid,"BiosHistoryRows"),(summary,"BiosHistorySummary"),(previous,"BiosHistoryPrevious"),
            (next,"BiosHistoryNext"),(refresh,"BiosHistoryRefresh")})
            System.Windows.Automation.AutomationProperties.SetAutomationId(element,id);
        previous.Click+=(_,_)=>{offset=Math.Max(0,offset-PageSize);Reload();};
        next.Click+=(_,_)=>{offset+=PageSize;Reload();};
        refresh.Click+=(_,_)=>{offset=0;Reload();};
        close.Click+=(_,_)=>Close();
        Reload();
    }
    private static Button ButtonFor(string label)=>new(){Content=label,MinHeight=28,Padding=new Thickness(10,4,10,4),Margin=new Thickness(5,0,0,4)};
    private void Column(string title,string property,double weight)=>grid.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
    private void Reload()
    {
        previous.IsEnabled=next.IsEnabled=false;
        try
        {
            var history=store.History(jobId,target,ownerKey,offset,PageSize);
            grid.ItemsSource=history.Observations;
            summary.Text=history.Total==0?"No saved observations for this identity.":
                $"{offset+1:N0}–{offset+history.Observations.Length:N0} of {history.Total:N0} observations | AD GUID {history.ObjectGuid}";
            previous.IsEnabled=offset>0;next.IsEnabled=offset+PageSize<history.Total;
        }
        catch(Exception ex)
        {
            grid.ItemsSource=null;
            summary.Text="History unavailable: "+RemoteWmiDiagnostics.SingleLine(ex.Message);
            offset=0;
        }
    }
}
