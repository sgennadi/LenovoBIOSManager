using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class RemoteSettingWindow:Window
{
    private readonly RemoteBiosInventory.RemoteSettingSession editor;
    private readonly Setting setting;
    private readonly string currentValue;
    private readonly string deviceKey;
    private readonly BiosPasswordInput password=new();
    private readonly ComboBox choices=new(){MinHeight=30};
    private readonly TextBlock help=new(){TextWrapping=TextWrapping.Wrap},status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Button apply=new(){Content="Apply",Padding=new Thickness(14,5,14,5)},
        close=new(){Content="Close",Padding=new Thickness(14,5,14,5),Margin=new Thickness(8,0,0,0)};
    private bool busy;
    internal ApplyResult? Result{get;private set;}

    internal RemoteSettingWindow(RemoteBiosInventory.RemoteSettingSession editor,string name)
    {
        this.editor=editor;var state=editor.Snapshot;
        setting=state.Inventory.Settings.Single(s=>s.Name==name);
        currentValue=RemoteSettingEdit.Current(state.Inventory,setting);
        deviceKey=BiosPasswordSession.RemoteKey(state.Target,state.DeviceHash);
        Title="Remote BIOS setting";Width=660;Height=480;MinWidth=440;MinHeight=340;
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
        Text(setting.Name+" = "+setting.DisplayValue,true);Text(setting.Description);
        Text("Firmware-reported new value ("+editor.ChoiceSource+")");
        choices.ItemsSource=state.Choices;choices.SelectedItem=currentValue;body.Children.Add(choices);
        help.Margin=new Thickness(0,7,0,7);body.Children.Add(help);
        if(editor.AuthenticationMode!="NoPassword")
        {
            Text("Existing supervisor password ("+editor.AuthenticationMode+")",true);
            password.Configure(editor.AuthenticationMode,deviceKey);body.Children.Add(password);
        }
        Text("One attempt per device boot on this admin workstation. Close other BIOS tools and coordinate with other administrators. No automatic reboot or retry.");
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        choices.SelectionChanged+=(_,_)=>Update();
        apply.Click+=async(_,_)=>await ApplyAsync();
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;else password.Clear();};
        Update();
    }
    private void Update()
    {
        string? value=choices.SelectedItem as string;
        help.Text=value is null?"Select a firmware-reported value.":BiosSettingHelp.DescribeValue(setting.Name,value);
        string? reason=value is null?"Select a new value.":RemoteSettingEdit.Reason(editor.Snapshot,new(setting.Name,currentValue,value),DateTimeOffset.UtcNow);
        choices.IsEnabled=password.IsEnabled=!busy&&!editor.Attempted;close.IsEnabled=!busy;
        apply.IsEnabled=!busy&&!editor.Attempted&&reason is null;
        if(!busy&&!editor.Attempted)status.Text=reason??"Ready for explicit confirmation.";
    }
    private async Task ApplyAsync()
    {
        if(!apply.IsEnabled||choices.SelectedItem is not string value)return;
        var state=editor.Snapshot;
        using var selected=editor.AuthenticationMode=="NoPassword"?null:password.Take();
        if(editor.AuthenticationMode!="NoPassword"&&selected is null)
        {status.Text="Enter the individual SVP in a supported format.";return;}
        if(MessageBox.Show(this,$"Apply to {state.Target}?\n\n{setting.Name}: {currentValue} → {value}\n\nStart from a clean reboot. Other firmware tools must not be running. Save acknowledgment is not verification.",
            "Confirm remote BIOS change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        string? secret=selected?.Read();
        busy=true;Update();status.Text="Revalidating device and recording intent before firmware Set/Save...";
        bool rejected=false;
        try
        {
            Result=await Task.Run(()=>editor.Apply(value,secret));
            rejected=Result.AuthenticationRejected;
            if(Result.Status=="SavedPendingReboot"&&selected is not null)
                BiosPasswordSession.RememberRemote(deviceKey,editor.AuthenticationMode,selected);
            status.Text=Result.Status+": "+Result.Message+(Result.BackupPath is string path?"\nIntent: "+path:"");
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
