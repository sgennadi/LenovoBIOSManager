using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class RemoteSettingWindow:Window
{
    private sealed record Row(Setting Setting,string Current,ComboBox Choices,TextBlock Help);
    private readonly Inventory inventory;
    private readonly RemoteReviewedChoice[] reviewedRows;
    private readonly string target,authenticationMode,choiceSource;
    private readonly string? deviceKey;
    private readonly Func<IReadOnlyList<Change>,DateTimeOffset,string?> validate;
    private readonly Func<IReadOnlyList<Change>,string?,ProfileApplyResult> execute;
    internal bool Attempted{get;private set;}
    private readonly List<Row> rows=[];
    private readonly BiosPasswordInput password=new();
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Button apply=new(){Content="Apply",Padding=new Thickness(14,5,14,5)},
        close=new(){Content="Close",Padding=new Thickness(14,5,14,5),Margin=new Thickness(8,0,0,0)};
    private bool busy;
    internal ProfileApplyResult? Result{get;private set;}

    internal RemoteSettingWindow(RemoteBiosInventory.RemoteSettingSession editor):this(
        editor.BatchSnapshot.Inventory,editor.BatchSnapshot.Rows,editor.BatchSnapshot.Target,editor.BatchSnapshot.DeviceHash,
        editor.AuthenticationMode,editor.ChoiceSource,
        (changes,now)=>RemoteSettingBatch.Reason(editor.BatchSnapshot,changes,now),editor.ApplyBatch){}

    internal RemoteSettingWindow(LocalSettingBatchSnapshot review):this(
        review.Inventory,review.Rows,Environment.MachineName+" (local)",null,
        RemoteSettingEdit.Inspect(review.Inventory).Mode,
        DesktopSettingPolicy.IsCandidate(review.Inventory)?"Embedded desktop Optional":"Firmware selection API",
        (changes,now)=>LocalSettingBatch.Reason(review,changes,now),
        (changes,secret)=>AuthenticatedSettingManager.ApplyBatch(review,changes,secret)){}

    private RemoteSettingWindow(Inventory inventory,RemoteReviewedChoice[] reviewedRows,string target,string? deviceHash,
        string authenticationMode,string choiceSource,Func<IReadOnlyList<Change>,DateTimeOffset,string?> validate,
        Func<IReadOnlyList<Change>,string?,ProfileApplyResult> execute)
    {
        this.inventory=inventory;this.reviewedRows=reviewedRows;this.target=target;this.authenticationMode=authenticationMode;
        this.choiceSource=choiceSource;this.validate=validate;this.execute=execute;
        deviceKey=deviceHash is null?null:BiosPasswordSession.RemoteKey(target,deviceHash);
        Title=deviceKey is null?"Local BIOS settings":"Remote BIOS settings";Width=780;Height=620;MinWidth=500;MinHeight=380;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(14)};
        var footer=new StackPanel();footer.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        actions.Children.Add(apply);actions.Children.Add(close);footer.Children.Add(actions);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var body=new StackPanel();
        void Text(string value,bool bold=false)=>body.Children.Add(new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,
            FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,0,0,7)});
        Text(target,true);Text(inventory.Model+" | BIOS "+inventory.BiosVersion);
        if(deviceHash is not null)Text("Device fingerprint: "+deviceHash);
        Text(choiceSource+" | "+reviewedRows.Length+" reviewed settings");
        foreach(var reviewed in reviewedRows)
        {
            var setting=inventory.Settings.Single(s=>s.Name==reviewed.Name);
            string current=RemoteSettingEdit.Current(inventory,setting);
            Text(setting.Name+" = "+current,true);Text(setting.Description);
            var choices=new ComboBox{MinHeight=30,ItemsSource=reviewed.Choices.Where(v=>
                Policy.IsPermittedValue(setting.Name,v)).ToArray(),SelectedItem=current};
            var help=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,12)};
            rows.Add(new(setting,current,choices,help));body.Children.Add(choices);body.Children.Add(help);
            choices.SelectionChanged+=(_,_)=>Update();
        }
        if(authenticationMode!="NoPassword")
        {
            Text("Existing supervisor password ("+authenticationMode+")",true);
            password.Configure(authenticationMode,deviceKey);body.Children.Add(password);
        }
        Text((deviceKey is null?"One batch and one Save in this local application session.":"One batch and one Save per device boot on this admin workstation.")+
            " Staging is not atomic. Close other BIOS tools and coordinate with other administrators. No automatic reboot or retry.");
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
            row.Choices.IsEnabled=!busy&&!Attempted;
        }
        var changes=Changes();
        string? reason=rows.Any(r=>r.Choices.SelectedItem is not string)?"Every reviewed row requires a selected value.":
            validate(changes,DateTimeOffset.UtcNow);
        password.IsEnabled=!busy&&!Attempted;close.IsEnabled=!busy;
        apply.IsEnabled=!busy&&!Attempted&&reason is null;
        apply.Content=changes.Length==0?"Apply":"Apply ("+changes.Length+")";
        if(!busy&&!Attempted)status.Text=reason??changes.Length+" change(s) ready for explicit confirmation.";
    }

    private async Task ApplyAsync()
    {
        if(!apply.IsEnabled)return;
        var changes=Changes();
        using var selected=authenticationMode=="NoPassword"?null:password.Take();
        if(authenticationMode!="NoPassword"&&selected is null)
        {status.Text="Enter the individual SVP in a supported format.";return;}
        string summary=string.Join("\n",changes.Select(c=>c.Name+": "+c.Expected+" → "+c.Desired));
        if(MessageBox.Show(this,$"Apply to {target}?\n\n{summary}\n\nStart from a clean reboot. Other firmware tools must not be running. One Save is not an atomic transaction.",
            "Confirm BIOS changes",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        string? secret=selected?.Read();
        busy=true;Attempted=true;Update();status.Text="Revalidating all reviewed settings and recording intent...";
        bool rejected=false;
        try
        {
            Result=await Task.Run(()=>execute(changes,secret));
            rejected=Result.AuthenticationRejected;
            if(Result.Status=="SavedPendingReboot"&&selected is not null)
            {
                if(deviceKey is null)BiosPasswordSession.RememberManual(selected);
                else BiosPasswordSession.RememberRemote(deviceKey,authenticationMode,selected);
            }
            status.Text=Result.Status+": "+Result.Message+"\nStages acknowledged: "+Result.StagedCount+"/"+changes.Length+
                " | Save: "+(Result.SaveAcknowledged?"acknowledged":"not acknowledged")+
                (Result.BackupPath is string path?"\nIntent: "+path:"");
        }
        catch(Exception ex){status.Text="Outcome requires review ("+ex.GetType().Name+").";}
        finally{secret=null;busy=false;Update();}
        if(rejected)
        {
            if(deviceKey is null)BiosPasswordInput.RequestIndividual(this);
            else
            {
                BiosPasswordSession.RequireRemoteIndividual(deviceKey);
                new RemoteSvpPromptWindow(target,deviceKey,authenticationMode){Owner=this}.ShowDialog();
            }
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
