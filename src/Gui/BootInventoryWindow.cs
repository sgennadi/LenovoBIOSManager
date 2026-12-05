using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class BootInventoryWindow : Window
{
    public BootInventoryWindow(FirmwareBootInventory report)
    {
        Title="UEFI Boot Manager — read only";
        Width=860; Height=580; MinWidth=550; MinHeight=350;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel{Margin=new Thickness(16)};
        var header=new TextBlock{
            Text=$"{report.FirmwareType} | {report.Access}\nSecure Boot: {Flag(report.SecureBoot)} | Setup Mode: {Flag(report.SetupMode)}\nCurrent: {report.CurrentId} | Next: {report.NextId}\nBootOrder: {string.Join(" → ",report.BootOrder.Select(n=>$"{n:X4}"))}",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)
        };
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};
        footer.Children.Add(new TextBlock{Text="Only existing firmware entries referenced by BootOrder, BootCurrent or BootNext are shown. No changes or reboot are performed.",TextWrapping=TextWrapping.Wrap});
        if(report.Warnings.Length>0)footer.Children.Add(new TextBox{Text=string.Join("\n",report.Warnings),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=100,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var close=new Button{Content="Close",IsCancel=true,HorizontalAlignment=HorizontalAlignment.Right,Padding=new Thickness(14,5,14,5),Margin=new Thickness(0,8,0,0)};
        close.Click+=(_,_)=>Close();footer.Children.Add(close);
        DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
        var grid=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
            ItemsSource=report.Entries.Select(e=>new {e.Id,e.Description,e.Active,e.Hidden,e.Valid,
                Path=string.Join(", ",e.PathKinds),e.Note}).ToArray()};
        void Column(string label,string property,DataGridLength width)=>grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new System.Windows.Data.Binding(property),Width=width});
        Column("Entry","Id",DataGridLength.Auto);
        Column("Description","Description",new DataGridLength(2,DataGridLengthUnitType.Star));
        Column("Active","Active",DataGridLength.Auto);
        Column("Valid","Valid",DataGridLength.Auto);
        Column("Path markers","Path",new DataGridLength(2,DataGridLengthUnitType.Star));
        Column("Hidden","Hidden",DataGridLength.Auto);
        Column("Note","Note",new DataGridLength(180));
        panel.Children.Add(grid);Content=panel;
    }
    private static string Flag(bool? state)=>state is bool b?(b?"Enabled":"Disabled"):"Unknown";
}
