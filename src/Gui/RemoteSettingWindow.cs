using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class RemoteSettingWindow:Window
{
    private sealed record Row(Setting Setting,string Current,ComboBox Choices,TextBlock Help);
    private readonly RemoteBiosInventory.RemoteSettingSession editor;
    private readonly List<Row> rows=[];
    private readonly string deviceKey;
    private readonly BiosPasswordInput password=new();
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Button apply=new(){Content="Apply",Padding=new Thickness(14,5,14,5)},
        close=new(){Content="Close",Padding=new Thickness(14,5,14,5),Margin=new Thickness(8,0,0,0)};
    private bool busy;
    internal ProfileApplyResult? Result{get;private set;}

    internal RemoteSettingWindow(RemoteBiosInventory.RemoteSettingSession editor)
    {
        this.editor=editor;var state=editor.BatchSnapshot;
        deviceKey=BiosPasswordSession.RemoteKey(state.Target,state.DeviceHash);
        Title="Remote BIOS settings";Width=780;Height=620;MinWidth=500;MinHeight=380;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(14)};
        var footer=new StackPanel();footer.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        actions.Children.Add(apply);actions.Children.Add(close);footer.Children.Add(actions);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var body=new StackPanel();
        void Text(string value,bool bold=false)=>body.Children.Add(new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,
            FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,0,0,7)});
        Text(state.Target,true);Text(state.Inventory.Model+" | BIOS "+state.Inventory.BiosVersion);
        Text("Device fingerprint: "+state.DeviceHash);
        Text(editor.ChoiceSource+" | "+state.Rows.Length+" reviewed settings");
        foreach(var reviewed in state.Rows)
        {
            var setting=state.Inventory.Settings.Single(s=>s.Name==reviewed.Name);
            string current=RemoteSettingEdit.Current(state.Inventory,setting);
            Text(setting.Name+" = "+current,true);Text(setting.Description);
            var choices=new ComboBox{MinHeight=30,ItemsSource=reviewed.Choices.Where(v=>
                Policy.IsPermittedValue(setting.Name,v)).ToArray(),SelectedItem=current};
            var help=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,12)};
            rows.Add(new(setting,current,choices,help));body.Children.Add(choices);body.Children.Add(help);
            choices.SelectionChanged+=(_,_)=>Update();
        }
        if(editor.AuthenticationMode!="NoPassword")
        {
            Text("Existing supervisor password ("+editor.AuthenticationMode+")",true);
            password.Configure(editor.AuthenticationMode,deviceKey);body.Children.Add(password);
        }
        Text("One batch and one Save per device boot on this admin workstation. Staging is not atomic. Close other BIOS tools and coordinate with other administrators. No automatic reboot or retry.");
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        apply.Click+=async(_,_)=>await ApplyAsync();
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;else password.Clear();};
        Update();
    }

    private Change[] Changes()=>rows.Where(r=>r.Choices.SelectedItem is string value&&value!=r.Current)
        .Select(r=>new Change(r.Setting.Name,r.Current,(string)r.Choices.SelectedItem)).ToArray();

    private void Update()
    {
        foreach(var row in rows)
        {
            row.Help.Text=row.Choices.SelectedItem is string value?BiosSettingHelp.DescribeValue(row.Setting.Name,value):
                "Current value unavailable; select only an explicit firmware value.";
            row.Choices.IsEnabled=!busy&&!editor.Attempted;
        }
        var changes=Changes();
        string? reason=rows.Any(r=>r.Choices.SelectedItem is not string)?"Every reviewed row requires a selected value.":
            RemoteSettingBatch.Reason(editor.BatchSnapshot,changes,DateTimeOffset.UtcNow);
        password.IsEnabled=!busy&&!editor.Attempted;close.IsEnabled=!busy;
        apply.IsEnabled=!busy&&!editor.Attempted&&reason is null;
        apply.Content=changes.Length==0?"Apply":"Apply ("+changes.Length+")";
        if(!busy&&!editor.Attempted)status.Text=reason??changes.Length+" change(s) ready for explicit confirmation.";
    }

    private async Task ApplyAsync()
    {
        if(!apply.IsEnabled)return;
        var changes=Changes();var state=editor.BatchSnapshot;
        using var selected=editor.AuthenticationMode=="NoPassword"?null:password.Take();
        if(editor.AuthenticationMode!="NoPassword"&&selected is null)
        {status.Text="Enter the individual SVP in a supported format.";return;}
        string summary=string.Join("\n",changes.Select(c=>c.Name+": "+c.Expected+" → "+c.Desired));
        if(MessageBox.Show(this,$"Apply to {state.Target}?\n\n{summary}\n\nStart from a clean reboot. Other firmware tools must not be running. One Save is not an atomic transaction.",
            "Confirm remote BIOS changes",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        string? secret=selected?.Read();
        busy=true;Update();status.Text="Revalidating all reviewed settings and recording intent...";
        bool rejected=false;
        try
        {
            Result=await Task.Run(()=>editor.ApplyBatch(changes,secret));
            rejected=Result.AuthenticationRejected;
            if(Result.Status=="SavedPendingReboot"&&selected is not null)
                BiosPasswordSession.RememberRemote(deviceKey,editor.AuthenticationMode,selected);
            status.Text=Result.Status+": "+Result.Message+"\nStages acknowledged: "+Result.StagedCount+"/"+changes.Length+
                " | Save: "+(Result.SaveAcknowledged?"acknowledged":"not acknowledged")+
                (Result.BackupPath is string path?"\nIntent: "+path:"");
        }
        catch(Exception ex){status.Text="Remote outcome requires review ("+ex.GetType().Name+").";}
        finally{secret=null;busy=false;Update();}
        if(rejected)
        {
            BiosPasswordSession.RequireRemoteIndividual(deviceKey);
            new RemoteSvpPromptWindow(state.Target,deviceKey,editor.AuthenticationMode){Owner=this}.ShowDialog();
        }
    }
}

internal sealed class RemoteSvpPromptWindow:Window
{
    internal RemoteSvpPromptWindow(string target,string key,string mode)
    {
        Title="Individual remote SVP";Width=540;Height=310;MinWidth=420;MinHeight=270;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(16)};
        panel.Children.Add(new TextBlock{Text=target,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text="Firmware rejected authorization. Check access and reboot/inspect the device before any new attempt. You may supply an individual SVP for the next explicit operation; it will not be tested now.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
        var field=new PasswordBox{MaxLength=64};panel.Children.Add(field);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};panel.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        var remember=new Button{Content="Use next time",Padding=new Thickness(9,4,9,4)};
        var cancel=new Button{Content="Cancel",IsCancel=true,Margin=new Thickness(8,0,0,0),Padding=new Thickness(9,4,9,4)};
        actions.Children.Add(remember);actions.Children.Add(cancel);panel.Children.Add(actions);
        remember.Click+=(_,_)=>{
            using var entered=field.SecurePassword;
            if(!BiosPasswordSession.Supports(mode,entered)){status.Text="Unsupported password format.";return;}
            BiosPasswordSession.SetRemote(key,mode,entered);field.Clear();DialogResult=true;
        };
        Closing+=(_,_)=>field.Clear();
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
}
