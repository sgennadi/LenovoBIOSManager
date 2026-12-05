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
    private bool busy;
    private sealed record Selection(string Name,string Value){public string Display=>$"{Name} = {Value}";}
    public SmartProfileWindow(Inventory snapshot)
    {
        baseline=snapshot;
        Title="Smart BIOS Profiles — read only";Width=810;Height=650;MinWidth=540;MinHeight=430;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Smart BIOS Profiles",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Select settings from the last BIOS scan to capture a focused baseline, or open a profile to check a fresh scan. No firmware writes are performed.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,10)});
        head.Children.Add(new TextBlock{Text="Profile name"});head.Children.Add(label);
        head.Children.Add(new TextBlock{Text="Select parameters (Ctrl / Shift for multiple)"});
        settings.ItemsSource=snapshot.Settings.Where(s=>Policy.IsPilotSetting(s.Name)&&Policy.IsSafeToken(s.Value))
            .GroupBy(s=>s.Name,StringComparer.Ordinal).Where(g=>g.Count()==1)
            .Select(g=>new Selection(g.Key,g.Single().Value)).ToArray();
        settings.DisplayMemberPath="Display";head.Children.Add(settings);head.Children.Add(status);
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{capture,import,copy,close})buttons.Children.Add(b);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);root.Children.Add(result);Content=root;
        capture.Click+=(_,_)=>Capture();
        import.Click+=async(_,_)=>await CheckAsync();
        copy.Click+=(_,_)=>{try{if(result.Text.Length>0)Clipboard.SetText(result.Text);}catch(Exception ex){status.Text=ex.Message;}};
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        settings.SelectionChanged+=(_,_)=>Update();
        status.Text="Source: "+snapshot.Model+" / "+snapshot.BiosVersion;
        Update();
    }
    private void Update()
    {
        capture.IsEnabled=!busy&&settings.SelectedItems.Count>0;import.IsEnabled=close.IsEnabled=!busy;
        copy.IsEnabled=!busy&&result.Text.Length>0;settings.IsEnabled=label.IsEnabled=!busy;
    }
    private void Capture()
    {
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
    private async Task CheckAsync()
    {
        var picker=new OpenFileDialog{Filter="BIOS profile (*.json)|*.json",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        busy=true;Update();status.Text="Reading current BIOS and firmware choices...";
        try
        {
            var report=await Task.Run(()=>SmartProfiles.Plan(SmartProfiles.Load(picker.FileName),provider.Scan(),provider.Selections));
            result.Text=JsonSerializer.Serialize(report,Codec.Json);
            status.Text=$"Matched: {report.Rows.Count(r=>r.Status=="Matched")} / {report.Rows.Length}; candidates: {report.Rows.Count(r=>r.Status=="PilotCandidate")}. No changes made.";
        }
        catch(Exception ex){status.Text="Profile check failed: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
