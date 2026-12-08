using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Reflection;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class ApplicationUpdateWindow:Window
{
    private readonly ComboBox channel=new(){ItemsSource=new[]{"stable","preview"},SelectedIndex=0,MinWidth=110};
    private readonly Button check=new(){Content="Check for updates",Padding=new Thickness(10,5,10,5)},
        cancel=new(){Content="Cancel",Padding=new Thickness(10,5,10,5)},
        open=new(){Content="Open release page",Padding=new Thickness(10,5,10,5)},
        close=new(){Content="Close",Padding=new Thickness(10,5,10,5)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly TextBox details=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly string version=ApplicationUpdates.CurrentVersion(Assembly.GetExecutingAssembly());
    private CancellationTokenSource? active;private ApplicationUpdateReport? result;
    public ApplicationUpdateWindow()
    {
        Title="Application Updates";Width=760;Height=500;MinWidth=520;MinHeight=380;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=13;
        var root=new DockPanel{Margin=new Thickness(14)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="Application Updates",FontSize=24,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Installed version: "+version,Margin=new Thickness(0,5,0,5)});
        header.Children.Add(new TextBlock{Text="Check the official project GitHub repository. No automatic installation or BIOS update.",TextWrapping=TextWrapping.Wrap});
        var choices=new WrapPanel{Margin=new Thickness(0,8,0,8)};
        choices.Children.Add(new TextBlock{Text="Channel: ",VerticalAlignment=VerticalAlignment.Center});
        choices.Children.Add(channel);header.Children.Add(choices);DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new StackPanel();footer.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var b in new[]{check,cancel,open,close}){b.Margin=new Thickness(4);actions.Children.Add(b);}
        footer.Children.Add(actions);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(details);Content=root;
        check.Click+=async(_,_)=>await CheckAsync();cancel.Click+=(_,_)=>{active?.Cancel();Update();};
        close.Click+=(_,_)=>Close();channel.SelectionChanged+=(_,_)=>{result=null;details.Clear();status.Text="Choose Check for updates.";Update();};
        open.Click+=(_,_)=>{
            if(result?.Release is not { } release)return;
            try{Process.Start(new ProcessStartInfo(release.ReleaseUrl){UseShellExecute=true});}
            catch(Exception ex){status.Text="Browser unavailable: "+ex.GetType().Name;}
        };
        Closing+=(_,e)=>{if(active is not null)e.Cancel=true;};status.Text="Choose Check for updates.";Update();
    }
    private void Update()
    {
        bool idle=active is null;
        check.IsEnabled=channel.IsEnabled=close.IsEnabled=idle;
        cancel.IsEnabled=active is not null&&!active.IsCancellationRequested;
        open.IsEnabled=idle&&result?.Release is not null;
    }
    private async Task CheckAsync()
    {
        if(active is not null)return;
        using var cts=new CancellationTokenSource();active=cts;result=null;details.Clear();Update();status.Text="Checking GitHub releases...";
        try
        {
            result=await ApplicationUpdates.CheckAsync(version,(string)channel.SelectedItem,cts.Token);
            details.Text=JsonSerializer.Serialize(result,Codec.Json);status.Text=result.Message;
        }
        catch(OperationCanceledException){status.Text="Check cancelled.";}
        catch(Exception ex){status.Text="Check failed: "+ex.Message;}
        finally{active=null;Update();}
    }
}
