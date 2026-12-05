using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class BootInventoryWindow : Window
{
    private FirmwareBootInventory report;
    private readonly TextBlock header=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
    private readonly TextBox warnings=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=90,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
    private readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single};
    private readonly Button schedule=new(){Content="Schedule next boot",Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button cancel=new(){Content="Cancel BootNext",Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button refresh=new(){Content="Refresh",Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button close=new(){Content="Close",Padding=new Thickness(12,5,12,5),IsCancel=true};
    private readonly CheckBox recovery=new(){Content="I have the BitLocker recovery key available",Margin=new Thickness(0,6,0,8)};
    private bool busy;
    private bool uncertain;
    private sealed record Row(FirmwareBootEntry Entry,string Path)
    {
        public string Id=>Entry.Id;
        public string Description=>Entry.Description;
        public bool Active=>Entry.Active;
        public bool Valid=>Entry.Valid;
        public bool Hidden=>Entry.Hidden;
    }
    public BootInventoryWindow(FirmwareBootInventory initial)
    {
        report=initial;
        Title="UEFI Boot Manager";
        Width=920;Height=630;MinWidth=620;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel{Margin=new Thickness(16)};
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};
        footer.Children.Add(new TextBlock{Text="Schedule only one existing firmware boot option. BootOrder is never written. No automatic restart. Use trusted boot media and have recovery information available.",TextWrapping=TextWrapping.Wrap});
        footer.Children.Add(warnings);footer.Children.Add(recovery);footer.Children.Add(status);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        buttons.Children.Add(schedule);buttons.Children.Add(cancel);buttons.Children.Add(refresh);buttons.Children.Add(close);
        footer.Children.Add(buttons);DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
        void Column(string label,string property,DataGridLength width)=>grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new System.Windows.Data.Binding(property),Width=width});
        Column("Entry","Id",DataGridLength.Auto);
        Column("Description","Description",new DataGridLength(2,DataGridLengthUnitType.Star));
        Column("Active","Active",DataGridLength.Auto);
        Column("Valid","Valid",DataGridLength.Auto);
        Column("Path markers","Path",new DataGridLength(2,DataGridLengthUnitType.Star));
        Column("Hidden","Hidden",DataGridLength.Auto);
        panel.Children.Add(grid);Content=panel;
        grid.SelectionChanged+=(_,_)=>UpdateButtons();
        schedule.Click+=async(_,_)=>await ScheduleAsync();
        cancel.Click+=async(_,_)=>await CancelAsync();
        refresh.Click+=async(_,_)=>await RunAsync(null);
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        ShowReport(initial);
    }
    private void ShowReport(FirmwareBootInventory value)
    {
        report=value;
        header.Text=$"{report.FirmwareType} | {report.Access}\nSecure Boot: {Flag(report.SecureBoot)} | Setup Mode: {Flag(report.SetupMode)}\nCurrent: {report.CurrentId} | Next: {report.NextId}\nBootOrder: {string.Join(" → ",report.BootOrder.Select(n=>$"{n:X4}"))}";
        warnings.Text=string.Join("\n",report.Warnings);
        warnings.Visibility=report.Warnings.Length==0?Visibility.Collapsed:Visibility.Visible;
        grid.ItemsSource=report.Entries.Select(e=>new Row(e,string.Join(", ",e.PathKinds))).ToArray();
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        bool enabled=!busy&&!uncertain&&WmiProvider.IsAdministrator();
        schedule.IsEnabled=enabled&&grid.SelectedItem is Row row&&
            BootNextPolicy.ValidateSchedule(report,row.Entry.Number,VolumeProtection.Off,false) is null;
        cancel.IsEnabled=enabled&&report.BootNext is not null;
        refresh.IsEnabled=!busy;close.IsEnabled=!busy;grid.IsEnabled=!busy;recovery.IsEnabled=!busy;
    }
    private async Task ScheduleAsync()
    {
        if(busy||uncertain||grid.SelectedItem is not Row row)return;
        bool ready=recovery.IsChecked==true;
        if(MessageBox.Show(this,$"Schedule {row.Id} — {row.Description} for the next restart?\n\nConfirm the selected media/server is trusted. Bootability is not guaranteed. BitLocker recovery may be required. No immediate restart.",
            "Confirm one-time boot",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await RunAsync(()=>FirmwareBootReader.Schedule(row.Entry.Number,ready));
    }
    private async Task CancelAsync()
    {
        if(busy||uncertain||report.BootNext is not ushort expected)return;
        if(MessageBox.Show(this,$"Cancel the currently scheduled Boot{expected:X4}?\nThis may cancel a task scheduled by another administrator.",
            "Confirm cancellation",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await RunAsync(()=>FirmwareBootReader.Cancel(expected));
    }
    private async Task RunAsync(Func<BootChangeResult>? operation)
    {
        if(busy)return;
        busy=true;UpdateButtons();status.Text="Reading firmware...";
        try
        {
            if(operation is not null)
            {
                var result=await Task.Run(operation);
                uncertain=result.Status=="UnknownWriteState";
                status.Text=$"{result.Status}: {result.Message}"+(result.BackupPath is null?"":$"\nSnapshot: {result.BackupPath}");
            }
            ShowReport(await Task.Run(FirmwareBootReader.Read));
            if(operation is null)status.Text=uncertain?"Previous write outcome uncertain. Inspect firmware; close this window before any further attempt.":"Refreshed.";
        }
        catch(Exception ex){uncertain=true;status.Text=$"Operation incomplete: {ex.Message}. Inspect firmware before retrying.";}
        finally{busy=false;UpdateButtons();}
    }
    private static string Flag(bool? state)=>state is bool b?(b?"Enabled":"Disabled"):"Unknown";
}
