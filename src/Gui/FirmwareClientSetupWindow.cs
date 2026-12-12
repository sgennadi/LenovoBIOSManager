using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareClientSetupWindow:Window
{
    private sealed record Inputs(string Path,string PlanHash,string CliHash);
    private Inputs? verified;
    private DateTimeOffset? verifiedUtc;
    private bool busy;
    private readonly bool profileMode;
    private readonly TextBox path=new(),hash=new(){MaxLength=64},cliHash=new(){MaxLength=64},
        result=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button browse=Btn("Browse..."),check=Btn("Check client"),apply=Btn("Set up reporting"),close=Btn("Close");
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly ProgressBar progress=new(){Height=5};
    public FirmwareClientSetupWindow(bool profileMode=false,string initialPlan="")
    {
        this.profileMode=profileMode;
        Title=profileMode?"Profile reporting client setup":"Client Setup";Width=780;Height=640;MinWidth=560;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var h in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var fields=new StackPanel();
        fields.Children.Add(new TextBlock{Text="Client Setup",FontSize=24,FontWeight=FontWeights.SemiBold});
        fields.Children.Add(new TextBlock{Text=profileMode?"Run elevated on a targeted Lenovo. Prepare the protected spool and new reporting-only SYSTEM task. Pinned CLI and manifest must already be installed locally. No BIOS writes.":
            "Run elevated on a targeted Lenovo Windows computer. Prepare a protected reporting spool and attempt directory, and register a new reporting-only SYSTEM task. The pinned CLI and job must already be installed in protected local locations. No firmware execution.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        fields.Children.Add(Field(profileMode?"ProfileReportingPlan.json":"ReportingPlan.json",path,browse));
        fields.Children.Add(Field("Reviewed reporting plan SHA-256",hash));
        fields.Children.Add(Field("Approved installed CLI SHA-256",cliHash));
        root.Children.Add(DialogLayout.TopForm(this,fields,300));
        Grid.SetRow(result,1);root.Children.Add(result);
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(progress);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
        foreach(var b in new[]{check,apply,close})actions.Children.Add(b);
        footer.Children.Add(actions);Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;
        browse.Click+=(_,_)=>{var picker=new OpenFileDialog{Filter="Reporting plan (*.json)|*.json",CheckFileExists=true};
            if(picker.ShowDialog(this)==true)path.Text=picker.FileName;};
        path.TextChanged+=(_,_)=>Reset();hash.TextChanged+=(_,_)=>Reset();cliHash.TextChanged+=(_,_)=>Reset();
        check.Click+=async(_,_)=>await RunAsync(false);apply.Click+=async(_,_)=>await RunAsync(true);
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;};path.Text=initialPlan;Reset();
    }
    private static Button Btn(string s)=>new(){Content=s,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static FrameworkElement Field(string title,TextBox box,Button? button=null)
    {
        var panel=new StackPanel{Margin=new Thickness(0,0,0,5)};
        panel.Children.Add(new TextBlock{Text=title});
        var row=new DockPanel();if(button is not null){DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);}
        row.Children.Add(box);panel.Children.Add(row);return panel;
    }
    private Inputs Current()=>new(path.Text.Trim(),hash.Text.Trim().ToUpperInvariant(),cliHash.Text.Trim().ToUpperInvariant());
    private bool Fresh(Inputs input)=>verified==input&&verifiedUtc is DateTimeOffset t&&
        DateTimeOffset.UtcNow>=t&&DateTimeOffset.UtcNow-t<=TimeSpan.FromMinutes(5);
    private void Reset(){verified=null;verifiedUtc=null;result.Clear();status.Text="No changes made. Check the client first.";Update();}
    private void Update()
    {
        var input=Current();bool idle=!busy;
        path.IsEnabled=hash.IsEnabled=cliHash.IsEnabled=browse.IsEnabled=close.IsEnabled=idle;
        check.IsEnabled=idle&&input.Path.Length>0&&WimReadiness.IsSha256(input.PlanHash)&&WimReadiness.IsSha256(input.CliHash);
        apply.IsEnabled=check.IsEnabled&&Fresh(input);progress.IsIndeterminate=busy;
    }
    private async Task RunAsync(bool create)
    {
        if(busy||!check.IsEnabled)return;
        var input=Current();
        if(create)
        {
            if(!Fresh(input)){Reset();status.Text="Check expired. Check client again.";return;}
            if(MessageBox.Show(this,"Create protected directories if missing and register the new reporting-only SYSTEM task? The scheduled report may run when due.",
                "Client Setup",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        }
        verified=null;verifiedUtc=null;busy=true;Update();status.Text=create?"Preparing local reporting...":"Checking client, approved files and task syntax...";
        try
        {
            var report=await Task.Run(()=>profileMode?FirmwareClientSetup.RunProfile(input.Path,input.PlanHash,input.CliHash,create):
                FirmwareClientSetup.Run(input.Path,input.PlanHash,input.CliHash,create));
            result.Text=JsonSerializer.Serialize(report,Codec.Json);status.Text=report.Status+": "+report.Message;
            if(!create&&report.Status=="ReadyForReview"){verified=input;verifiedUtc=DateTimeOffset.UtcNow;}
        }
        catch(Exception ex){status.Text="Setup unavailable: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
