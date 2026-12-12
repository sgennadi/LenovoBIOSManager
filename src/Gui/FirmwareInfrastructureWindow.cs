using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareInfrastructureWindow:Window
{
    private sealed record Inputs(string PlanPath,string Hash,string Parent);
    private Inputs? previewInput,checkedInput;
    private DateTimeOffset? checkedUtc;
    private sealed record PreviewPlan(string Share,FirmwareReportingFolder[] Folders,string Destination,string Summary);
    private PreviewPlan? plan;
    private readonly bool profileMode;
    private bool busy;
    private readonly TextBox path=new(),hash=new(){MaxLength=64},parent=new();
    private readonly Button browsePlan=Btn("Browse..."),browseParent=Btn("Browse..."),
        preview=Btn("Preview plan"),check=Btn("Check server"),apply=Btn("Create new share"),close=Btn("Close");
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    private readonly ProgressBar progress=new(){Height=5};
    private readonly DataGrid roster=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true};
    private readonly TextBox result=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=55};

    public FirmwareInfrastructureWindow(bool profileMode=false,string initialPlan="")
    {
        this.profileMode=profileMode;
        Title=profileMode?"Profile reporting infrastructure":"Infrastructure Setup";Width=980;Height=700;MinWidth=600;MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=13;UseLayoutRounding=true;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var h in new[]{GridLength.Auto,new GridLength(2,GridUnitType.Star),new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var fields=new StackPanel();
        fields.Children.Add(new TextBlock{Text="Infrastructure Setup",FontSize=24,FontWeight=FontWeights.SemiBold});
        fields.Children.Add(new TextBlock{Text="Preview a reviewed reporting plan. Check and create only on the named domain member file server as administrator. Existing shares and folders are never taken over.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        fields.Children.Add(Field(profileMode?"ProfileReportingPlan.json":"ReportingPlan.json",path,browsePlan));
        fields.Children.Add(Field("Independently reviewed SHA-256",hash));
        fields.Children.Add(Field("Existing protected local NTFS parent",parent,browseParent));
        fields.Children.Add(summary);
        var steps=new WrapPanel();steps.Children.Add(preview);steps.Children.Add(check);steps.Children.Add(apply);
        fields.Children.Add(steps);
        root.Children.Add(DialogLayout.TopForm(this,fields,360));
        Column("Computer","Target",1.4);Column("Computer SID","ComputerSid",1.8);Column("New SMB directory","UncPath",2);
        Grid.SetRow(roster,1);root.Children.Add(roster);
        Grid.SetRow(result,2);root.Children.Add(result);
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(progress);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};actions.Children.Add(close);footer.Children.Add(actions);
        Grid.SetRow(footer,3);root.Children.Add(footer);Content=root;
        browsePlan.Click+=(_,_)=>{var picker=new OpenFileDialog{Filter="Reporting plan (*.json)|*.json",CheckFileExists=true};
            if(picker.ShowDialog(this)==true)path.Text=picker.FileName;};
        browseParent.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Select an existing protected local NTFS parent"};
            if(picker.ShowDialog(this)==true)parent.Text=picker.FolderName;};
        path.TextChanged+=(_,_)=>Reset();hash.TextChanged+=(_,_)=>Reset();parent.TextChanged+=(_,_)=>Reset();
        preview.Click+=async(_,_)=>await PreviewAsync();
        check.Click+=async(_,_)=>await RunAsync(false);
        apply.Click+=async(_,_)=>await RunAsync(true);
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        path.Text=initialPlan;Reset();
    }
    private static Button Btn(string value)=>new(){Content=value,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static FrameworkElement Field(string label,TextBox box,Button? button=null)
    {
        var stack=new StackPanel{Margin=new Thickness(0,0,0,5)};
        stack.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,3)});
        var dock=new DockPanel();
        if(button is not null){DockPanel.SetDock(button,Dock.Right);dock.Children.Add(button);}
        dock.Children.Add(box);stack.Children.Add(dock);return stack;
    }
    private void Column(string label,string property,double width)=>roster.Columns.Add(new DataGridTextColumn{
        Header=label,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    private Inputs Current()=>new(path.Text.Trim(),hash.Text.Trim().ToUpperInvariant(),parent.Text.Trim());
    private bool FreshCheck(Inputs input)=>checkedInput==input&&checkedUtc is DateTimeOffset t&&
        DateTimeOffset.UtcNow>=t&&DateTimeOffset.UtcNow-t<=TimeSpan.FromMinutes(5);
    private void Reset()
    {
        plan=null;previewInput=checkedInput=null;checkedUtc=null;roster.ItemsSource=null;result.Clear();
        summary.Text="Select the plan, its approved digest and the existing local parent.";
        status.Text="No changes made.";Update();
    }
    private void Update()
    {
        var input=Current();bool idle=!busy;
        browsePlan.IsEnabled=browseParent.IsEnabled=path.IsEnabled=hash.IsEnabled=parent.IsEnabled=close.IsEnabled=idle;
        preview.IsEnabled=idle&&input.PlanPath.Length>0&&input.Parent.Length>0&&WimReadiness.IsSha256(input.Hash);
        check.IsEnabled=idle&&plan is not null&&previewInput==input;
        apply.IsEnabled=check.IsEnabled&&FreshCheck(input);
        progress.IsIndeterminate=busy;
    }
    private async Task PreviewAsync()
    {
        if(busy||!preview.IsEnabled)return;
        var input=Current();Reset();busy=true;Update();status.Text="Validating pinned reporting plan...";
        try
        {
            var data=await Task.Run(()=>{
                if(profileMode)
                {
                    var p=ProfileReportingPlanner.Load(input.PlanPath,input.Hash,DateTimeOffset.UtcNow);
                    return new PreviewPlan(p.ReportShare,p.Folders,ProfileReportingPlanner.Destination(input.Parent,p),
                        $"BIOS profiles | expires {p.TaskEndUtc:u}");
                }
                var loaded=FirmwareReportingInfrastructurePolicy.Load(input.PlanPath,input.Hash,DateTimeOffset.UtcNow);
                return new PreviewPlan(loaded.ReportShare,loaded.Folders,FirmwareReportingInfrastructurePolicy.Destination(input.Parent,loaded),
                    $"Wave {loaded.Wave} | expires {loaded.TaskEndUtc:u}");
            });
            plan=data;previewInput=input;roster.ItemsSource=plan.Folders;
            summary.Text=$"{plan.Share} | {plan.Folders.Length} computers | {plan.Summary}";
            result.Text="New local root: "+plan.Destination+Environment.NewLine+
                "SYSTEM and Administrators: full control."+Environment.NewLine+
                "Each listed computer SID: access to its own reporting directory and its own report files."+Environment.NewLine+
                "Encrypted SMB, access-based enumeration, no offline caching. No existing resources changed.";
            status.Text="Plan preview loaded. Run Check server on the intended file server.";
        }
        catch(Exception ex){status.Text="Preview failed: "+ex.Message;}
        finally{busy=false;Update();}
    }
    private async Task RunAsync(bool create)
    {
        var input=Current();
        if(busy||plan is null||previewInput!=input)return;
        if(create)
        {
            if(!FreshCheck(input)){checkedInput=null;status.Text="Check expired. Run Check server again.";Update();return;}
            string destination=plan.Destination;
            if(MessageBox.Show(this,"Create the new reporting share "+plan.Share+" at "+destination+
                "? Existing resources will not be taken over. A failed creation may leave partial resources.",
                "Create reporting infrastructure",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        }
        checkedInput=null;checkedUtc=null;busy=true;Update();
        status.Text=create?"Creating new isolated reporting infrastructure...":"Checking server and current AD account SIDs...";
        try
        {
            var outcome=await Task.Run(()=>profileMode?FirmwareReportingInfrastructure.RunProfile(input.PlanPath,input.Hash,input.Parent,create):
                FirmwareReportingInfrastructure.Run(input.PlanPath,input.Hash,input.Parent,create));
            result.Text=JsonSerializer.Serialize(outcome,Codec.Json);status.Text=outcome.Status+": "+outcome.Message;
            if(!create&&outcome.Status=="ReadyForReview"){checkedInput=input;checkedUtc=DateTimeOffset.UtcNow;}
        }
        catch(Exception ex){status.Text="Infrastructure operation unavailable: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
