using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class LiveWimBootWindow : Window
{
    private readonly TextBox folder=new(){Margin=new Thickness(0,0,8,0)};
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,8)};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly ProgressBar progress=new(){Height=5,IsIndeterminate=true,Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,8)};
    private readonly Button browse=Button("Browse"),check=Button("Check prepared folder"),schedule=Button("Schedule next boot"),
        cancel=Button("Cancel WinPE boot"),refresh=Button("Refresh"),copy=Button("Copy report"),close=Button("Close");
    private readonly CheckBox trusted=new(){Content="I verified the image source and control the staging folder",Margin=new Thickness(0,6,0,8)};
    private WimPendingStatus? state;
    private string? checkedFolder;
    private bool ready,busy,uncertain;
    private static Button Button(string label)=>new(){Content=label,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,6)};
    public LiveWimBootWindow(string? initialFolder)
    {
        Title="WinPE one-time boot — experimental";
        Width=840;Height=620;MinWidth=560;MinHeight=450;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        folder.Text=initialFolder??"";
        var root=new DockPanel{Margin=new Thickness(16)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="WinPE one-time boot",FontSize=21,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Windows BootSequence only. The default loader and permanent menu are preserved. No automatic restart. Use on a test computer until actual WinPE boot is validated.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,12)});
        header.Children.Add(new TextBlock{Text="Completed WinPE staging directory"});
        var path=new DockPanel{Margin=new Thickness(0,4,0,0)};
        DockPanel.SetDock(browse,Dock.Right);path.Children.Add(browse);path.Children.Add(folder);header.Children.Add(path);
        header.Children.Add(trusted);header.Children.Add(summary);header.Children.Add(progress);
        var formScroll=DialogLayout.TopForm(this,header);
        DockPanel.SetDock(formScroll,Dock.Top);root.Children.Add(formScroll);
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{check,schedule,cancel,refresh,copy,close})footer.Children.Add(b);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(report);Content=root;
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Select completed staging folder"};if(picker.ShowDialog(this)==true)folder.Text=picker.FolderName;};
        folder.TextChanged+=(_,_)=>{ready=false;checkedFolder=null;trusted.IsChecked=false;UpdateButtons();};
        trusted.Checked+=(_,_)=>UpdateButtons();trusted.Unchecked+=(_,_)=>UpdateButtons();
        check.Click+=async(_,_)=>await CheckAsync();
        schedule.Click+=async(_,_)=>await ScheduleAsync();
        cancel.Click+=async(_,_)=>await CancelAsync();
        refresh.Click+=async(_,_)=>await RefreshAsync();
        copy.Click+=(_,_)=>{try{if(report.Text.Length>0)Clipboard.SetText(summary.Text+"\n\n"+report.Text);}catch(Exception ex){MessageBox.Show(this,ex.Message,"Clipboard");}};
        close.IsCancel=true;close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Loaded+=async(_,_)=>await RefreshAsync();
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        bool elevated=WmiProvider.IsAdministrator();
        folder.IsEnabled=browse.IsEnabled=trusted.IsEnabled=!busy;
        check.IsEnabled=!busy&&elevated&&!string.IsNullOrWhiteSpace(folder.Text);
        schedule.IsEnabled=!busy&&!uncertain&&elevated&&ready&&state?.Status=="Idle"&&trusted.IsChecked==true&&
            checkedFolder==folder.Text.Trim();
        cancel.IsEnabled=!busy&&!uncertain&&elevated&&state?.CanCancel==true;
        refresh.IsEnabled=!busy;copy.IsEnabled=!busy&&report.Text.Length>0;close.IsEnabled=!busy;
        progress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
    }
    private void SetBusy(bool value){busy=value;UpdateButtons();}
    private void ShowState(WimPendingStatus value)
    {
        state=value;
        summary.Text=$"BCD status: {value.Status} | BootSequence: {(value.BootSequence.Length==0?"None":string.Join(", ",value.BootSequence))}\n{value.Message}";
        if(uncertain)summary.Text+="\nPrevious operation outcome uncertain. Inspect before another attempt.";
    }
    private void Append(object value)
    {
        if(report.Text.Length>0)report.AppendText("\n\n");
        report.AppendText(JsonSerializer.Serialize(value,Codec.Json));
        report.ScrollToEnd();
    }
    private async Task RefreshAsync()
    {
        if(busy)return;
        SetBusy(true);
        try{ready=false;checkedFolder=null;ShowState(await Task.Run(OneTimeBcd.Status));Append(state!);}
        catch(Exception ex){state=null;summary.Text="Read failed: "+ex.Message;}
        finally{SetBusy(false);}
    }
    private async Task CheckAsync()
    {
        if(busy)return;
        string selected=folder.Text.Trim();
        ready=false;checkedFolder=null;
        SetBusy(true);summary.Text="Checking image, BCD, encryption and RAM...";
        try
        {
            var result=await Task.Run(()=>WimPreflight.Inspect(selected));
            Append(result);
            ShowState(await Task.Run(OneTimeBcd.Status));
            ready=result.PreliminaryReady&&state?.Status=="Idle";checkedFolder=selected;
            summary.Text+="\nPreflight: "+(ready?"passed (preliminary)":"not ready");
        }
        catch(Exception ex){summary.Text="Check failed: "+ex.Message;}
        finally{SetBusy(false);}
    }
    private async Task ScheduleAsync()
    {
        if(!schedule.IsEnabled)return;
        string selected=folder.Text.Trim();
        if(MessageBox.Show(this,$"Schedule the trusted WinPE in:\n{selected}\n\nThe next manual restart may boot into WinPE instead of Windows. No automatic restart. Continue?",
            "Confirm next boot",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await ChangeAsync(()=>OneTimeBcd.Schedule(selected));
    }
    private async Task CancelAsync()
    {
        if(!cancel.IsEnabled||state is not {CanCancel:true}||state.BootSequence.Length!=1)return;
        Guid id=state.BootSequence[0];
        if(MessageBox.Show(this,$"Remove the pending application BootSequence {id:B}?\nThe image and private BCD objects will remain.",
            "Confirm cancellation",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await ChangeAsync(()=>OneTimeBcd.Cancel(id));
    }
    private async Task ChangeAsync(Func<OneTimeWimResult> operation)
    {
        SetBusy(true);ready=false;checkedFolder=null;summary.Text="Updating one-time BCD state...";
        try
        {
            var result=await Task.Run(operation);
            uncertain=result.Status=="UnknownWriteState";
            Append(result);
            ShowState(await Task.Run(OneTimeBcd.Status));
            summary.Text+=$"\n{result.Status}: {result.Message}";
            if(result.JournalDirectory is not null)summary.Text+=$"\nJournal: {result.JournalDirectory}";
        }
        catch(Exception ex){uncertain=true;summary.Text="Operation outcome uncertain: "+ex.Message;}
        finally{SetBusy(false);}
    }
}
