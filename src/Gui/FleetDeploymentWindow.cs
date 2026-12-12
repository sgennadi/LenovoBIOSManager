using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FleetDeploymentWindow:Window
{
    private sealed record TargetRow(string Target,string Status,string Message,string Model,string Bios,int Changes,
        FleetProfileTarget? Result)
    {
        public string Authorization=>Result?.Plan?.AuthorizationMode switch
        {
            "PasswordFree"=>"Password-free",
            "ExistingSVP"=>"SVP / "+(Result.SvpInterface??"Unknown"),
            _=>"Not determined"
        };
        public static TargetRow Pending(string target)=>new(target,"Queued","","","",0,null);
        public static TargetRow From(FleetProfileTarget row)=>new(row.Target,row.Status,row.Message,
            row.Plan?.TargetModel??"",row.Plan?.TargetBios??"",
            row.Plan?.Rows.Count(r=>r.Status=="PilotCandidate")??0,row);
    }
    private readonly string[] targets;
    private readonly DataGrid grid=Table(),settings=Table();
    private readonly ComboBox parallelism=new(){ItemsSource=new[]{1,2,4,8},SelectedItem=4,Width=65};
    private readonly ComboBox authorization=new(){ItemsSource=new[]{"Auto-detect SVP","Password-free","Existing SVP"},SelectedIndex=0,MinWidth=140,
        Margin=new Thickness(8,0,0,0)};
    private readonly TextBox source=new(){IsReadOnly=true},digest=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock profileInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,6)},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)},
        detail=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    private readonly ProgressBar progress=new(){Height=6};
    private readonly Button browse=ButtonFor("Load profile..."),plan=ButtonFor("Prepare plans"),
        cancel=ButtonFor("Cancel queue"),export=ButtonFor("Export manifest..."),
        copy=ButtonFor("Copy SHA-256"),close=ButtonFor("Close");
    private SmartProfile? profile;
    private FleetProfileManifest? manifest;
    private CancellationTokenSource? operation;

    public FleetDeploymentWindow(string[] selected)
    {
        targets=RemoteBatchInventory.Targets(selected);
        Title="Fleet BIOS Deployment — planning";
        Width=960;Height=700;MinWidth=510;MinHeight=440;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var height in new[]{GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto,
            new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=height});
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Fleet BIOS Deployment",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{
            Text=targets.Length+" selected computers. Prepare read-only device-bound plans for an approved local silent deployment. No BIOS changes from this window.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        var pathRow=new DockPanel();
        DockPanel.SetDock(browse,Dock.Right);pathRow.Children.Add(browse);pathRow.Children.Add(source);
        head.Children.Add(pathRow);head.Children.Add(profileInfo);
        var controls=new WrapPanel();
        controls.Children.Add(new TextBlock{Text="Parallel queries",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
        controls.Children.Add(parallelism);controls.Children.Add(authorization);controls.Children.Add(plan);controls.Children.Add(cancel);
        head.Children.Add(controls);head.Children.Add(status);head.Children.Add(progress);
        root.Children.Add(head);

        Column(grid,"Computer","Target",2);Column(grid,"Status","Status",1.3);
        Column(grid,"Model","Model",1.1);Column(grid,"BIOS","Bios",1.1);
        Column(grid,"Changes","Changes",0.7);Column(grid,"Authorization","Authorization",1.3);
        Column(settings,"Setting","Name",1.5);Column(settings,"Current","Current",1);
        Column(settings,"Desired","Desired",1);Column(settings,"Status","Status",1.2);
        Column(settings,"Detail","Detail",2);
        grid.ItemsSource=targets.Select(TargetRow.Pending).ToArray();
        Grid.SetRow(grid,1);root.Children.Add(grid);
        Grid.SetRow(detail,2);root.Children.Add(detail);
        Grid.SetRow(settings,3);root.Children.Add(settings);
        var footer=new StackPanel{Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(new TextBlock{Text="Exported manifest SHA-256 (review before approving)",TextWrapping=TextWrapping.Wrap});
        footer.Children.Add(digest);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,5,0,0)};
        foreach(var b in new[]{export,copy,close})actions.Children.Add(b);
        footer.Children.Add(actions);Grid.SetRow(footer,4);root.Children.Add(footer);Content=root;
        browse.Click+=(_,_)=>LoadProfile();
        plan.Click+=async(_,_)=>await PrepareAsync();
        cancel.Click+=(_,_)=>{
            operation?.Cancel();cancel.IsEnabled=false;
            status.Text="Cancelling queued plans; active WMI queries must return.";
        };
        grid.SelectionChanged+=(_,_)=>ShowDetail();
        authorization.SelectionChanged+=(_,_)=>{
            if(operation is not null||saving)return;
            manifest=null;digest.Clear();
            grid.ItemsSource=targets.Select(TargetRow.Pending).ToArray();
            status.Text="Authorization mode changed. Prepare a new read-only plan.";
            ShowDetail();Update();
        };
        export.Click+=async(_,_)=>await ExportAsync();
        copy.Click+=(_,_)=>{try{if(digest.Text.Length>0)Clipboard.SetText(digest.Text);}
            catch(Exception ex){status.Text=ex.Message;}};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(operation is not null||saving){e.Cancel=true;status.Text="An operation is running; cancel the queue if needed.";}};
        status.Text="Load a reviewed Smart Profile. Planning will not write any firmware settings.";
        Update();
    }

    private bool saving;
    private static Button ButtonFor(string text)=>new(){Content=text,Padding=new Thickness(10,4,10,4),
        Margin=new Thickness(6,0,0,4),MinHeight=28};
    private static DataGrid Table()=>new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true};
    private static void Column(DataGrid grid,string title,string property,double width)=>grid.Columns.Add(
        new DataGridTextColumn{Header=title,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});

    private void Update()
    {
        bool idle=operation is null&&!saving;
        browse.IsEnabled=parallelism.IsEnabled=authorization.IsEnabled=close.IsEnabled=idle;
        plan.IsEnabled=idle&&profile is not null;
        cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;
        export.IsEnabled=idle&&manifest is not null;
        copy.IsEnabled=idle&&digest.Text.Length==64;
        progress.IsIndeterminate=!idle;
    }

    private void LoadProfile()
    {
        if(operation is not null||saving)return;
        var picker=new OpenFileDialog{Filter="Smart Profile (*.json)|*.json",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        profile=null;manifest=null;source.Clear();digest.Clear();
        profileInfo.Text="";grid.ItemsSource=targets.Select(TargetRow.Pending).ToArray();ShowDetail();
        try
        {
            profile=SmartProfiles.Load(picker.FileName);
            source.Text=picker.FileName;
            profileInfo.Text=profile.Name+" | "+profile.SourceModel+" | "+profile.SourceBios+
                " | "+profile.Settings.Length+" settings";
            status.Text="Profile loaded. Prepare plans for the selected computers.";
        }
        catch(Exception ex){status.Text="Profile unavailable: "+ex.Message;}
        Update();
    }

    private void ShowDetail()
    {
        if(grid.SelectedItem is TargetRow row&&row.Result is not null)
        {
            detail.Text=row.Target+": "+row.Message+
                (row.Result.SvpInterface is string mode?" Existing SVP / "+mode+".":"");
            settings.ItemsSource=row.Result.Plan?.Rows;
        }
        else{detail.Text="Select a prepared target to inspect its individual plan.";settings.ItemsSource=null;}
    }

    private async Task PrepareAsync()
    {
        if(operation is not null||saving||profile is null||parallelism.SelectedItem is not int degree)return;
        var selectedProfile=profile;
        var mode=authorization.SelectedIndex switch{1=>FleetProfileAuthorization.PasswordFree,
            2=>FleetProfileAuthorization.ExistingSvp,_=>FleetProfileAuthorization.AutoDetect};
        using var cts=new CancellationTokenSource();
        operation=cts;manifest=null;digest.Clear();
        grid.ItemsSource=targets.Select(TargetRow.Pending).ToArray();ShowDetail();
        status.Text="Reading remote identity, firmware settings and supported choices...";Update();
        try
        {
            manifest=await FleetProfileDeployment.PlanAsync(selectedProfile,targets,(target,p)=>RemoteBiosInventory.PlanProfile(target,p,mode),
                degree,cts.Token);
            grid.ItemsSource=manifest.Targets.Select(TargetRow.From).ToArray();
            status.Text=manifest.ReadyCount+" ready, "+manifest.AlreadyMatchedCount+" already matched, "+
                manifest.BlockedCount+" blocked or not started. "+
                manifest.Targets.Count(r=>r.Status=="Ready"&&r.Plan?.AuthorizationMode=="ExistingSVP")+" ready targets require SVP at local execution. Inspect plans before export. No changes made.";
        }
        catch(Exception ex){status.Text="Planning unavailable: "+ex.Message;}
        finally{operation=null;ShowDetail();Update();}
    }

    private async Task ExportAsync()
    {
        if(operation is not null||saving||manifest is null)return;
        var snapshot=manifest;
        var picker=new SaveFileDialog{Filter="Fleet manifest (*.json)|*.json",AddExtension=true,
            FileName="Fleet-BIOS-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json",OverwritePrompt=true};
        if(picker.ShowDialog(this)!=true)return;
        saving=true;digest.Clear();Update();
        try
        {
            var saved=await Task.Run(()=>FleetProfileDeployment.Export(picker.FileName,snapshot));
            digest.Text=saved.Sha256;
            status.Text="Manifest exported to "+saved.Path+". Review it and distribute the approved digest independently. No deployment started.";
        }
        catch(Exception ex){status.Text="Export not completed: "+ex.Message;}
        finally{saving=false;Update();}
    }
}
