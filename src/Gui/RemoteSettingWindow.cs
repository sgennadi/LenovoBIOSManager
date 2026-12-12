using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class RemoteSettingWindow:Window
{
    private readonly RemoteBiosInventory.RemoteSettingSession editor;
    private readonly Setting setting;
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
        Text("Firmware-reported new value");
        choices.ItemsSource=state.Choices;choices.SelectedItem=setting.Value;body.Children.Add(choices);
        help.Margin=new Thickness(0,7,0,7);body.Children.Add(help);
        Text("Password-free pilot. One attempt per device boot on this admin workstation. Close other BIOS tools and coordinate with other administrators. No automatic reboot or retry.");
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        choices.SelectionChanged+=(_,_)=>Update();
        apply.Click+=async(_,_)=>await ApplyAsync();
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Update();
    }
    private void Update()
    {
        string? value=choices.SelectedItem as string;
        help.Text=value is null?"Select a firmware-reported value.":BiosSettingHelp.DescribeValue(setting.Name,value);
        string? reason=value is null?"Select a new value.":RemoteSettingEdit.Reason(editor.Snapshot,new(setting.Name,setting.Value,value),DateTimeOffset.UtcNow);
        choices.IsEnabled=!busy&&!editor.Attempted;close.IsEnabled=!busy;
        apply.IsEnabled=!busy&&!editor.Attempted&&reason is null;
        if(!busy&&!editor.Attempted)status.Text=reason??"Ready for explicit confirmation.";
    }
    private async Task ApplyAsync()
    {
        if(!apply.IsEnabled||choices.SelectedItem is not string value)return;
        var state=editor.Snapshot;
        if(MessageBox.Show(this,$"Apply to {state.Target}?\n\n{setting.Name}: {setting.Value} → {value}\n\nStart from a clean reboot. Other firmware tools must not be running. Save acknowledgment is not verification.",
            "Confirm remote BIOS change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        busy=true;Update();status.Text="Revalidating device and recording intent before firmware Set/Save...";
        try
        {
            Result=await Task.Run(()=>editor.Apply(value));
            status.Text=Result.Status+": "+Result.Message+(Result.BackupPath is string path?"\nIntent: "+path:"");
        }
        catch(Exception ex){status.Text="Remote outcome requires review ("+ex.GetType().Name+").";}
        finally{busy=false;Update();}
    }
}
