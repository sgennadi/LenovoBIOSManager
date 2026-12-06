using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class FleetComplianceWindow:Window
{
    private readonly RemoteBatchReport? supplied;
    private readonly TextBox inventory=new(),reference=new();
    private readonly ComboBox mode=new(){ItemsSource=new[]{"Smart Profile","Full snapshot"},SelectedIndex=0,MinWidth=140};
    private readonly ComboBox filter=new(){ItemsSource=new[]{"All","Compliant","NonCompliant","ReviewModel","ReviewBios","ReviewSettings","NotEvaluated","NotApplicable"},SelectedIndex=0,MinWidth=140};
    private readonly DataGrid devices=GridFor(),groups=GridFor(),differences=GridFor();
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly TextBlock detail=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    private readonly Button compare=ButtonFor("Compare"),export=ButtonFor("Export JSON..."),close=ButtonFor("Close");
    private readonly ProgressBar progress=new(){Height=5};
    private readonly StackPanel fields=new();
    private FleetComplianceReport? report;
    private bool busy;

    public FleetComplianceWindow(RemoteBatchReport? batch=null)
    {
        supplied=batch;
        Title="BIOS Compliance Manager";Width=1080;Height=720;MinWidth=520;MinHeight=440;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var height in new[]{GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto,
            new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=height});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="BIOS Compliance Manager",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{Text="Offline comparison of captured BIOS values. Different model or firmware requires review. No remote connection or write.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,8)});
        if(batch is null)AddPath(fields,"Mass Inventory JSON",inventory);
        else fields.Children.Add(new TextBlock{Text=batch.Total+" computers — current inventory session",Margin=new Thickness(0,0,0,6)});
        var options=new WrapPanel{Margin=new Thickness(0,0,0,6)};
        options.Children.Add(new TextBlock{Text="Reference type",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
        options.Children.Add(mode);options.Children.Add(compare);
        fields.Children.Add(options);
        AddPath(fields,"Approved reference JSON",reference);
        heading.Children.Add(fields);
        heading.Children.Add(summary);heading.Children.Add(progress);
        root.Children.Add(heading);

        Column(devices,"Computer","Target",2);Column(devices,"Model","Model",1.2);
        Column(devices,"BIOS","Bios",1.2);Column(devices,"Status","Status",1.4);
        Column(devices,"Matched","Matched",0.7);Column(devices,"Changed","Changed",0.7);
        Column(devices,"Missing","Missing",0.7);Column(devices,"Extra","Extra",0.6);
        Column(devices,"Ambiguous","Ambiguous",0.8);
        Column(groups,"Model","Model",1.5);Column(groups,"BIOS","Bios",1.5);
        Column(groups,"Total","Total",0.7);Column(groups,"Compliant","Compliant",1);
        Column(groups,"Non-compliant","NonCompliant",1);Column(groups,"Review","Review",0.8);
        Column(groups,"N/A","NotApplicable",0.6);
        Column(differences,"Setting","Name",1.5);Column(differences,"Status","Status",0.8);
        Column(differences,"Expected","Expected",1.5);Column(differences,"Actual","Actual",1.5);

        var devicePanel=new DockPanel();
        var filterRow=new WrapPanel{Margin=new Thickness(6)};
        filterRow.Children.Add(new TextBlock{Text="Filter",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
        filterRow.Children.Add(filter);DockPanel.SetDock(filterRow,Dock.Top);
        devicePanel.Children.Add(filterRow);devicePanel.Children.Add(devices);
        var tabs=new TabControl();
        tabs.Items.Add(new TabItem{Header="Computers",Content=devicePanel});
        tabs.Items.Add(new TabItem{Header="Model / BIOS groups",Content=groups});
        Grid.SetRow(tabs,1);root.Children.Add(tabs);
        Grid.SetRow(detail,2);root.Children.Add(detail);
        Grid.SetRow(differences,3);root.Children.Add(differences);
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(export);footer.Children.Add(close);
        Grid.SetRow(footer,4);root.Children.Add(footer);Content=root;
        inventory.TextChanged+=(_,_)=>InvalidateReport();
        reference.TextChanged+=(_,_)=>InvalidateReport();
        mode.SelectionChanged+=(_,_)=>InvalidateReport();
        filter.SelectionChanged+=(_,_)=>FilterRows();
        devices.SelectionChanged+=(_,_)=>ShowDetail();
        compare.Click+=async(_,_)=>await CompareAsync();
        export.Click+=(_,_)=>Export();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        summary.Text="Select a reviewed profile or reference snapshot.";
        Update();
    }

    private static DataGrid GridFor()=>new(){AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,
        SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true};
    private static Button ButtonFor(string text)=>new(){Content=text,Padding=new Thickness(10,5,10,5),
        Margin=new Thickness(8,0,0,4),MinHeight=28};
    private static void Column(DataGrid grid,string title,string property,double size)=>grid.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),Width=new DataGridLength(size,DataGridLengthUnitType.Star)});
    private void AddPath(StackPanel panel,string label,TextBox input)
    {
        panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,3)});
        var row=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var browse=ButtonFor("Browse...");
        DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(input);
        System.Windows.Automation.AutomationProperties.SetName(input,label);
        browse.Click+=(_,_)=>{
            var picker=new OpenFileDialog{Filter="JSON files (*.json)|*.json",CheckFileExists=true};
            if(picker.ShowDialog(this)==true)input.Text=picker.FileName;
        };
        panel.Children.Add(row);
    }
    private void Update()
    {
        fields.IsEnabled=!busy;close.IsEnabled=!busy;
        compare.IsEnabled=!busy&&(supplied is not null||!string.IsNullOrWhiteSpace(inventory.Text))&&
            !string.IsNullOrWhiteSpace(reference.Text)&&mode.SelectedIndex is 0 or 1;
        export.IsEnabled=!busy&&report is not null;progress.IsIndeterminate=busy;
    }
    private void InvalidateReport()
    {
        if(busy)return;
        report=null;devices.ItemsSource=null;groups.ItemsSource=null;differences.ItemsSource=null;
        detail.Text="";summary.Text="Select a reviewed profile or reference snapshot.";Update();
    }
    private void FilterRows()
    {
        string value=filter.SelectedItem as string??"All";
        devices.ItemsSource=report?.Results.Where(r=>value=="All"||r.Status==value).ToArray();
        ShowDetail();
    }
    private void ShowDetail()
    {
        if(devices.SelectedItem is FleetComplianceRow row)
        {
            differences.ItemsSource=row.Differences;
            detail.Text=row.Target+": "+row.Detail+
                (row.DifferencesTruncated?" First "+row.Differences.Length+" of "+row.DifferenceCount+" differences shown.":"");
        }
        else {differences.ItemsSource=null;detail.Text="Select a computer to see its differences.";}
    }
    private async Task CompareAsync()
    {
        if(busy||!compare.IsEnabled)return;
        string sourcePath=inventory.Text.Trim(),referencePath=reference.Text.Trim();
        bool full=mode.SelectedIndex==1;
        InvalidateReport();busy=true;summary.Text="Comparing captured BIOS values...";Update();
        try
        {
            report=await Task.Run(()=>{
                var batch=supplied??FleetCompliance.LoadBatch(sourcePath);
                return full?FleetCompliance.Compare(batch,ProfileComparison.LoadSnapshot(referencePath)):
                    FleetCompliance.Compare(batch,SmartProfiles.Load(referencePath));
            });
            groups.ItemsSource=report.Groups;
            filter.SelectedIndex=0;FilterRows();
            summary.Text=report.Status+": "+report.Compliant+" compliant, "+report.NonCompliant+
                " non-compliant, "+report.Review+" review, "+report.NotApplicable+" not applicable. "+
                "Inventory finished "+report.InventoryFinishedUtc.ToLocalTime().ToString("g")+".";
        }
        catch(Exception ex){summary.Text="Comparison unavailable: "+ex.Message;}
        finally{busy=false;Update();}
    }
    private void Export()
    {
        if(busy||report is null)return;
        var picker=new SaveFileDialog{Filter="JSON report (*.json)|*.json",AddExtension=true,
            FileName="BIOS-Compliance-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json",OverwritePrompt=true};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(output,report,Codec.Json);output.Flush(true);
            summary.Text="Report exported. Captured BIOS settings and computer names are internal data.";
        }
        catch(Exception ex){summary.Text="Export not completed: "+ex.Message;}
    }
}
