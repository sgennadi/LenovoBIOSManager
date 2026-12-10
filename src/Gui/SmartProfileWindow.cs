using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class SmartProfileWindow : Window
{
    private readonly WmiProvider provider=new();
    private readonly Inventory baseline;
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly TextBox label=new(){Text="Classroom baseline",Margin=new Thickness(0,4,0,8)};
    private readonly ListBox settings=new(){SelectionMode=SelectionMode.Extended,MinHeight=90,MaxHeight=180};
    private readonly TextBox result=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button capture=new(){Content="Export selected profile",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private readonly Button import=new(){Content="Load and check profile",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private readonly Button copy=new(){Content="Copy plan",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private readonly Button close=new(){Content="Close",Padding=new Thickness(10,5,10,5),IsCancel=true};
    private readonly Button apply=new(){Content="Apply checked profile",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private readonly bool allowWrite;
    private SmartProfile? loadedProfile;
    private SmartProfilePlan? checkedPlan;
    private Inventory? checkedInventory;
    private readonly BiosPasswordInput svp=new(){Margin=new Thickness(0,4,0,8)};
    private readonly StackPanel svpPanel=new(){Visibility=Visibility.Collapsed};
    private bool busy;
    public bool WriteAttempted {get;private set;}
    private sealed record Selection(string Name,string Value){public string Display=>$"{Name} = {Value}";}
    public SmartProfileWindow(Inventory snapshot,bool allowWrite)
    {
        baseline=snapshot;this.allowWrite=allowWrite;
        Title="Smart BIOS Profiles — pilot";Width=810;Height=650;MinWidth=540;MinHeight=430;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Smart BIOS Profiles",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Select settings from the last BIOS scan to capture a focused baseline, or open a profile to check a fresh scan. Preview first; applying requires matching firmware, eligible settings and explicit confirmation. Enter the existing SVP only when the protected plan requires it.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,10)});
        head.Children.Add(new TextBlock{Text="Profile name"});head.Children.Add(label);
        head.Children.Add(new TextBlock{Text="Select parameters (Ctrl / Shift for multiple)"});
        settings.ItemsSource=snapshot.Settings.Where(s=>Policy.IsPilotSetting(s.Name)&&Policy.IsSafeToken(s.Value))
            .GroupBy(s=>s.Name,StringComparer.Ordinal).Where(g=>g.Count()==1)
            .Select(g=>new Selection(g.Key,g.Single().Value)).ToArray();
        settings.DisplayMemberPath="Display";head.Children.Add(settings);head.Children.Add(status);
        svpPanel.Children.Add(new TextBlock{Text="Existing supervisor password (not saved)"});
        svpPanel.Children.Add(svp);head.Children.Add(svpPanel);
        var formScroll=DialogLayout.TopForm(this,head);
        DockPanel.SetDock(formScroll,Dock.Top);root.Children.Add(formScroll);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{capture,import,apply,copy,close})buttons.Children.Add(b);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);root.Children.Add(result);Content=root;
        capture.Click+=(_,_)=>Capture();
        import.Click+=async(_,_)=>await CheckAsync();
        apply.Click+=async(_,_)=>await ApplyAsync();
        copy.Click+=(_,_)=>{try{if(result.Text.Length>0)Clipboard.SetText(result.Text);}catch(Exception ex){status.Text=ex.Message;}};
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;else svp.Clear();};
        settings.SelectionChanged+=(_,_)=>Update();
        status.Text="Source: "+snapshot.Model+" / "+snapshot.BiosVersion;
        Update();
    }
    private void Update()
    {
        capture.IsEnabled=!busy&&settings.SelectedItems.Count>0;import.IsEnabled=close.IsEnabled=!busy;
        apply.IsEnabled=!busy&&allowWrite&&!WriteAttempted&&WmiProvider.IsAdministrator()&&loadedProfile is not null&&checkedPlan is not null&&!checkedPlan.AllMatched&&ProfileApplyPolicy.BlockReason(loadedProfile,checkedPlan) is null;
        bool protectedPlan=checkedPlan?.AuthorizationMode=="ExistingSVP";
        svpPanel.Visibility=protectedPlan?Visibility.Visible:Visibility.Collapsed;
        svp.IsEnabled=protectedPlan&&!busy&&apply.IsEnabled;
        apply.Content=protectedPlan?"Apply profile with SVP":"Apply checked profile";
        copy.IsEnabled=!busy&&result.Text.Length>0;settings.IsEnabled=label.IsEnabled=!busy;
    }
    private void Capture()
    {
        loadedProfile=null;checkedPlan=null;checkedInventory=null;svp.Clear();
        try
        {
            var profile=SmartProfiles.Capture(baseline,label.Text.Trim(),settings.SelectedItems.Cast<Selection>().Select(s=>s.Name));
            var picker=new SaveFileDialog{Filter="BIOS profile (*.json)|*.json",FileName="BIOS-Profile.json",AddExtension=true};
            if(picker.ShowDialog(this)!=true)return;
            SmartProfiles.Save(picker.FileName,profile);
            result.Text=JsonSerializer.Serialize(profile,Codec.Json);status.Text="Profile exported: "+picker.FileName;
        }
        catch(Exception ex){status.Text=ex.Message;}
        finally{Update();}
    }
    private async Task ApplyAsync()
    {
        if(!apply.IsEnabled||loadedProfile is null||checkedPlan is null)return;
        var profile=loadedProfile;var plan=checkedPlan;var inventory=checkedInventory;
        bool protectedPlan=plan.AuthorizationMode=="ExistingSVP";
        using var selected=protectedPlan?svp.Take():null;
        if(protectedPlan&&selected is null){status.Text="Enter this computer's SVP in a supported format.";return;}
        string secret=selected?.Read()??"";
        if(protectedPlan&&(inventory is null||!AuthenticatedSettings.SafePassword(AuthenticatedSettings.Inspect(inventory),secret)))
        {secret="";status.Text="Enter the existing SVP in a supported format.";return;}
        string changes=string.Join("\n",plan.Rows.Where(r=>r.Status=="PilotCandidate").Select(r=>$"{r.Name}: {r.Current} -> {r.Desired}"));
        if(MessageBox.Show(this,$"Apply to this test computer?\n\n{changes}\n\nRestart before this operation if any BIOS changes may be pending. Close other firmware utilities. A backup is written first. No automatic retry or reboot; this is not an atomic transaction.",
            "Confirm BIOS profile",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes){secret="";return;}
        busy=true;WriteAttempted=true;Update();status.Text="Revalidating and applying checked profile...";
        bool requestIndividual=false;
        try
        {
            var report=await Task.Run(()=>protectedPlan?
                AuthenticatedSettingManager.ApplyProfile(profile,plan,inventory!,secret):
                new ProfileApplyService(provider).Apply(profile,plan,WmiProvider.BackupDirectory));
            result.Text=JsonSerializer.Serialize(report,Codec.Json);status.Text=report.Status+": "+report.Message;
            requestIndividual=protectedPlan&&(report.AuthenticationRejected||report.Status=="AuthenticationFailed");
            if(selected is not null&&report.Status=="SavedPendingReboot")BiosPasswordSession.RememberManual(selected);
        }
        catch(Exception){status.Text="Result uncertain; inspect firmware before another attempt.";}
        finally{secret="";loadedProfile=null;checkedPlan=null;checkedInventory=null;svp.Clear();busy=false;Update();}
        if(requestIndividual)BiosPasswordInput.RequestIndividual(this);
    }
    private async Task CheckAsync()
    {
        var picker=new OpenFileDialog{Filter="BIOS profile (*.json)|*.json",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        loadedProfile=null;checkedPlan=null;checkedInventory=null;svp.Clear();
        busy=true;Update();status.Text="Reading current BIOS and firmware choices...";
        try
        {
            var profile=SmartProfiles.Load(picker.FileName);
            var checkedState=await Task.Run(()=>{
                var scan=provider.Scan();
                bool protectedPlan=AuthenticatedSettings.Inspect(scan).Eligible;
                return (Inventory:scan,Plan:SmartProfiles.Plan(profile,scan,provider.Selections,protectedPlan));
            });
            var report=checkedState.Plan;
            loadedProfile=profile;checkedPlan=report;checkedInventory=checkedState.Inventory;
            svp.Configure(report.AuthorizationMode=="ExistingSVP"?AuthenticatedSettings.Inspect(checkedState.Inventory).Mode:null);
            result.Text=JsonSerializer.Serialize(report,Codec.Json);
            status.Text=$"Matched: {report.Rows.Count(r=>r.Status=="Matched")} / {report.Rows.Length}; candidates: {report.Rows.Count(r=>r.Status=="PilotCandidate")}. No changes made.";
        }
        catch(Exception ex){status.Text="Profile check failed: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
