using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class NetworkWimWindow : Window
{
    private readonly TextBox wimUrl=new(),wimHash=new(),sdiUrl=new(),sdiHash=new();
    private readonly CheckBox allowHttp=new(){Content="Allow plain HTTP with independently verified SHA-256",Margin=new Thickness(0,8,0,6)};
    private readonly StackPanel fields=new();
    private readonly ProgressBar bar=new(){Minimum=0,Maximum=100,Height=9,Margin=new Thickness(0,6,0,6)};
    private readonly TextBlock stage=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button start=new(){Content="Download and prepare",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button cancel=new(){Content="Cancel download",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,0),IsEnabled=false};
    private readonly Button close=new(){Content="Close",Padding=new Thickness(10,5,10,5),IsCancel=true};
    private readonly string parent;
    private readonly bool backup;
    private CancellationTokenSource? cancellation;
    private bool busy,preparing;
    public string? PreparedFolder{get;private set;}
    public NetworkWimWindow(string parent,bool backup)
    {
        this.parent=parent;this.backup=backup;
        Title="Network / FOG WinPE download";Width=790;Height=680;MinWidth=540;MinHeight=470;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        fields.Children.Add(new TextBlock{Text="Network / FOG WinPE",FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
        fields.Children.Add(new TextBlock{Text="Enter direct static file URLs and hashes from a trusted independent source. HTTPS certificate validation is not bypassed. No credentials, redirects or automatic reboot.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
        Add("Boot WIM URL",wimUrl);Add("Expected WIM SHA-256",wimHash);
        Add("Boot SDI URL",sdiUrl);Add("Expected SDI SHA-256",sdiHash);
        fields.Children.Add(allowHttp);
        fields.Children.Add(new TextBlock{Text="Staging parent: "+parent,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        var scroll=DialogLayout.TopForm(this,fields);
        DockPanel.SetDock(scroll,Dock.Top);root.Children.Add(scroll);
        var footer=new StackPanel();
        footer.Children.Add(stage);footer.Children.Add(bar);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,4,0,0)};
        buttons.Children.Add(start);buttons.Children.Add(cancel);buttons.Children.Add(close);footer.Children.Add(buttons);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(report);Content=root;
        start.Click+=async(_,_)=>await StartAsync();
        cancel.Click+=(_,_)=>{if(!preparing){cancellation?.Cancel();cancel.IsEnabled=false;stage.Text="Cancelling download...";}};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        start.IsEnabled=WmiProvider.IsAdministrator();
    }
    private void Add(string name,TextBox input)
    {
        fields.Children.Add(new TextBlock{Text=name});
        input.Margin=new Thickness(0,3,0,8);fields.Children.Add(input);
    }
    private async Task StartAsync()
    {
        if(busy)return;
        string wu=wimUrl.Text.Trim(),wh=wimHash.Text.Trim(),su=sdiUrl.Text.Trim(),sh=sdiHash.Text.Trim();
        bool http=allowHttp.IsChecked==true;
        try
        {
            _=MediaDownload.Source(wu,wh,"WIM",MediaDownload.MaxWim,http);
            _=MediaDownload.Source(su,sh,"SDI",MediaDownload.MaxSdi,http);
        }
        catch(Exception ex){report.Text=ex.Message;return;}
        busy=true;preparing=false;PreparedFolder=null;fields.IsEnabled=false;start.IsEnabled=false;close.IsEnabled=false;cancel.IsEnabled=true;
        report.Clear();bar.Value=0;bar.IsIndeterminate=true;stage.Text="Connecting...";
        using var cts=new CancellationTokenSource();cancellation=cts;
        var progress=new Progress<TransferProgress>(p=>
        {
            if(!busy||!ReferenceEquals(cancellation,cts))return;
            preparing=p.TotalBytes==0;
            cancel.IsEnabled=!preparing&&!cts.IsCancellationRequested;
            bar.IsIndeterminate=preparing;
            if(!preparing)bar.Value=p.Percent;
            stage.Text=preparing?p.Stage:$"{p.Stage}: {p.Percent:F1}% ({p.Bytes/1048576.0:F1}/{p.TotalBytes/1048576.0:F1} MiB)";
        });
        try
        {
            var result=await Task.Run(()=>NetworkWimPreparation.PrepareAsync(wu,wh,su,sh,parent,http,backup,progress,cts.Token));
            report.Text=JsonSerializer.Serialize(result,Codec.Json);
            if(result.Status=="OfflinePrepared")PreparedFolder=result.Directory;
            stage.Text=result.Status;
            if(result.Status=="OfflinePrepared")bar.Value=100;
        }
        catch(Exception ex){report.Text=ex.Message;stage.Text="Failed";}
        finally
        {
            busy=false;preparing=false;cancellation=null;fields.IsEnabled=true;start.IsEnabled=true;
            cancel.IsEnabled=false;close.IsEnabled=true;bar.IsIndeterminate=false;
        }
    }
}
