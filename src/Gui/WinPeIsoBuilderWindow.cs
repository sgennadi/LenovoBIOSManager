using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class WinPeIsoBuilderWindow:Window
{
    private readonly TextBox source=new(),sourceHash=new(){MaxLength=64},tool=new(),toolHash=new(){MaxLength=64},
        parent=new(),adk=new(){Text="auto"},prepared=new(),wimHash=new(){MaxLength=64};
    private readonly CheckBox bootEx=new(){Content="Use Windows UEFI CA 2023 (/bootex)",Margin=new Thickness(0,8,0,6)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,5)};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    private readonly ProgressBar progress=new(){Height=6,IsIndeterminate=false};
    private readonly TabControl tabs=new();
    private readonly StackPanel common=new(),prepareFields=new(),isoFields=new();
    private readonly Button prepareButton=ActionButton("Prepare WIM"),
        pipelineButton=ActionButton("Prepare WIM + ISO"),isoButton=ActionButton("Create ISO"),
        copyButton=ActionButton("Copy report"),closeButton=ActionButton("Close");
    private bool busy;
    private readonly bool elevated=WmiProvider.IsAdministrator();

    public WinPeIsoBuilderWindow(string sourceWim,string destination)
    {
        Title="WinPE ISO Builder";
        Width=810;Height=690;MinWidth=490;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=new System.Windows.Media.FontFamily("Segoe UI");
        FontSize=13;UseLayoutRounding=true;
        source.Text=sourceWim;parent.Text=destination;
        string bundled=FindBundledTool();
        if(bundled.Length>0)tool.Text=bundled;
        var root=new Grid{Margin=new Thickness(14)};
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(140)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="Build WinPE media",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{
            Text="Offline preparation only. The original WIM and the computer's BIOS are not changed. Use trusted input hashes and a protected local NTFS workspace.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        root.Children.Add(heading);
        var form=new StackPanel();
        AddPath(common,"Output parent (administrator-controlled folder)",parent,()=>PickFolder(parent));
        AddPath(common,"Windows ADK root (auto = standard installation)",adk,()=>PickFolder(adk));
        common.Children.Add(bootEx);
        common.Children.Add(new TextBlock{Text="Unchecked: standard ADK BIOS/UEFI media. Checked: requires ADK with /bootex; actual Secure Boot acceptance must be tested.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        form.Children.Add(common);
        AddPath(prepareFields,"Source boot.wim",source,()=>PickFile(source,"WIM image (*.wim)|*.wim"));
        var standard=new Button{Content="Use standard ADK boot.wim",HorizontalAlignment=HorizontalAlignment.Left,
            Padding=new Thickness(8,3,8,3),Margin=new Thickness(0,0,0,5)};
        standard.Click+=(_,_)=>SelectAdkWim();
        prepareFields.Children.Add(standard);
        AddHash(prepareFields,"Expected source WIM SHA-256",sourceHash);
        AddPath(prepareFields,"LenovoBIOSManager.WinPE.exe",tool,
            ()=>PickFile(tool,"WinPE CLI (LenovoBIOSManager.WinPE.exe)|LenovoBIOSManager.WinPE.exe"));
        AddHash(prepareFields,"Expected WinPE CLI SHA-256",toolHash);
        prepareFields.Children.Add(new TextBlock{
            Text="Matching WinPE-WMI and WinPE-NetFX components are installed from the selected ADK when missing. Optional StorageWMI and its complete dependency chain are included when the matching CABs are available. Startup scripts are unchanged. With the current bundled CLI, run X:\\LenovoBIOSManager\\LenovoBIOSManager.WinPE.exe audit --silent after boot for a read-only log beside the tool.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,6)});
        var prepareActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Left};
        prepareActions.Children.Add(prepareButton);prepareActions.Children.Add(pipelineButton);
        prepareFields.Children.Add(prepareActions);
        AddPath(isoFields,"Completed injection directory (contains boot.wim and Injection.json)",prepared,
            ()=>PickFolder(prepared));
        AddHash(isoFields,"Approved prepared WIM SHA-256",wimHash);
        isoFields.Children.Add(new TextBlock{Text="Use the output of Prepare WIM or an independently reviewed injection directory. The builder checks the manifest and the WIM again.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,6)});
        isoButton.HorizontalAlignment=HorizontalAlignment.Left;isoFields.Children.Add(isoButton);
        tabs.Items.Add(new TabItem{Header="Prepare WIM",Content=prepareFields});
        tabs.Items.Add(new TabItem{Header="Create ISO",Content=isoFields});
        prepareFields.Margin=isoFields.Margin=new Thickness(8);
        tabs.SelectedIndex=0;form.Children.Add(tabs);
        var scroll=new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Grid.SetRow(scroll,1);root.Children.Add(scroll);
        var stage=new StackPanel{Margin=new Thickness(0,4,0,8)};
        stage.Children.Add(status);stage.Children.Add(progress);
        Grid.SetRow(stage,2);root.Children.Add(stage);
        Grid.SetRow(report,3);root.Children.Add(report);
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(copyButton);footer.Children.Add(closeButton);
        Grid.SetRow(footer,4);root.Children.Add(footer);Content=root;

        source.TextChanged+=(_,_)=>{sourceHash.Clear();Update();};
        tool.TextChanged+=(_,_)=>{toolHash.Clear();Update();};
        prepared.TextChanged+=(_,_)=>{wimHash.Clear();Update();};
        foreach(var box in new[]{sourceHash,toolHash,wimHash,parent,adk})box.TextChanged+=(_,_)=>Update();
        prepareButton.Click+=async(_,_)=>await PrepareAsync(false);
        pipelineButton.Click+=async(_,_)=>await PrepareAsync(true);
        isoButton.Click+=async(_,_)=>await IsoAsync();
        copyButton.Click+=(_,_)=>{try{if(report.Text.Length>0)Clipboard.SetText(report.Text);}
            catch(Exception ex){status.Text=ex.Message;}};
        closeButton.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="Offline servicing is running. Do not terminate DISM or ADK tools."; }};
        status.Text=elevated?"Ready. Supply independently approved SHA-256 values.":
            "Run Lenovo BIOS Manager as administrator to build media.";
        Update();
    }

    private static Button ActionButton(string name)=>new(){Content=name,Padding=new Thickness(10,5,10,5),
        Margin=new Thickness(0,0,8,4),MinHeight=28};

    private static string FindBundledTool()
    {
        string name=WinPeInjectionPolicy.ToolName,baseDir=AppContext.BaseDirectory;
        foreach(string path in new[]{Path.Combine(baseDir,"WinPE",name),
            Path.Combine(baseDir,"..","CLI","WinPE",name)})
            if(File.Exists(path))return Path.GetFullPath(path);
        return "";
    }

    private void SelectAdkWim()
    {
        try
        {
            string root=adk.Text.Trim();
            if(root.Equals("auto",StringComparison.OrdinalIgnoreCase))
                root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Windows Kits\10\Assessment and Deployment Kit");
            if(string.IsNullOrWhiteSpace(root))throw new ArgumentException("Select the ADK root first.");
            string path=Path.Combine(root,@"Windows Preinstallation Environment\amd64\en-us\winpe.wim");
            if(!File.Exists(path)){status.Text="Standard en-us ADK WIM not found. Browse to your approved WIM.";return;}
            source.Text=path;
            status.Text="Selected standard ADK WIM. Enter its independently approved SHA-256.";
        }
        catch(Exception ex){status.Text=ex.Message;}
    }

    private void AddPath(StackPanel panel,string title,TextBox box,Action browse)
    {
        panel.Children.Add(new TextBlock{Text=title,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,3)});
        var row=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var button=new Button{Content="Browse...",Padding=new Thickness(8,3,8,3),Margin=new Thickness(6,0,0,0)};
        DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);row.Children.Add(box);
        button.Click+=(_,_)=>browse();
        System.Windows.Automation.AutomationProperties.SetName(box,title);
        panel.Children.Add(row);
    }
    private static void AddHash(StackPanel panel,string title,TextBox box)
    {
        panel.Children.Add(new TextBlock{Text=title,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,3)});
        box.Margin=new Thickness(0,0,0,6);
        System.Windows.Automation.AutomationProperties.SetName(box,title);
        panel.Children.Add(box);
    }
    private void PickFolder(TextBox target)
    {
        var picker=new OpenFolderDialog();
        if(picker.ShowDialog(this)==true)target.Text=picker.FolderName;
    }
    private void PickFile(TextBox target,string filter)
    {
        var picker=new OpenFileDialog{Filter=filter,CheckFileExists=true};
        if(picker.ShowDialog(this)==true)target.Text=picker.FileName;
    }

    private bool CommonReady=>!busy&&elevated&&!string.IsNullOrWhiteSpace(parent.Text)&&
        !string.IsNullOrWhiteSpace(adk.Text);
    private bool PrepareReady=>CommonReady&&!string.IsNullOrWhiteSpace(source.Text)&&!string.IsNullOrWhiteSpace(tool.Text)&&
        WimReadiness.IsSha256(sourceHash.Text.Trim())&&WimReadiness.IsSha256(toolHash.Text.Trim());
    private bool IsoReady=>CommonReady&&!string.IsNullOrWhiteSpace(prepared.Text)&&WimReadiness.IsSha256(wimHash.Text.Trim());
    private void Update()
    {
        common.IsEnabled=tabs.IsEnabled=!busy;
        prepareButton.IsEnabled=pipelineButton.IsEnabled=PrepareReady;
        isoButton.IsEnabled=IsoReady;
        copyButton.IsEnabled=!busy&&report.Text.Length>0;
        closeButton.IsEnabled=!busy;
        progress.IsIndeterminate=busy;
    }
    private void Begin(string message){busy=true;report.Clear();status.Text=message;Update();}
    private void Finish(){busy=false;Update();}
    private void ShowReport(object value)=>report.Text=JsonSerializer.Serialize(value,Codec.Json);

    private async Task PrepareAsync(bool buildIso)
    {
        if(!PrepareReady)return;
        string w=source.Text.Trim(),wh=sourceHash.Text.Trim(),exe=tool.Text.Trim(),eh=toolHash.Text.Trim(),
            output=parent.Text.Trim(),adkPath=adk.Text.Trim();
        bool useBootEx=bootEx.IsChecked==true;
        Begin("Preparing WIM: copying, installing missing ADK components, injecting and verifying...");
        // Invalidate old prepared inputs before starting a new build.
        prepared.Clear();wimHash.Clear();
        try
        {
            var result=await Task.Run(()=>WinPeInjection.Prepare(w,wh,exe,eh,output,adkPath));
            ShowReport(result);status.Text=result.Status+": "+result.Message;
            if(result.Status!="InjectedForReview"||string.IsNullOrWhiteSpace(result.Directory)||
                !WimReadiness.IsSha256(result.WimSha256))return;
            string directory=result.Directory!,digest=result.WimSha256!;
            prepared.Text=directory;
            wimHash.Text=digest; // Derived from the verified output of this run.
            tabs.SelectedIndex=1;
            if(!buildIso)return;
            status.Text="WIM verified. Creating "+(useBootEx?"CA 2023 /bootex":"standard")+" ISO and verifying readback...";
            var iso=await Task.Run(()=>WinPeIsoBuilder.Build(directory,digest,output,adkPath,useBootEx));
            ShowReport(new{Injection=result,Iso=iso});
            status.Text=iso.Status+": "+iso.Message;
            if(iso.Status=="BuiltForReview")status.Text+=" "+iso.Iso;
        }
        catch(Exception ex){status.Text=$"{ex.GetType().Name}: {ex.Message}";}
        finally{Finish();}
    }

    private async Task IsoAsync()
    {
        if(!IsoReady)return;
        string directory=prepared.Text.Trim(),digest=wimHash.Text.Trim(),output=parent.Text.Trim(),adkPath=adk.Text.Trim();
        bool useBootEx=bootEx.IsChecked==true;
        Begin("Creating "+(useBootEx?"CA 2023 /bootex":"standard")+" ISO and verifying readback...");
        try
        {
            var result=await Task.Run(()=>WinPeIsoBuilder.Build(directory,digest,output,adkPath,useBootEx));
            ShowReport(result);status.Text=result.Status+": "+result.Message;
            if(result.Status=="BuiltForReview")status.Text+=" "+result.Iso;
        }
        catch(Exception ex){status.Text=$"{ex.GetType().Name}: {ex.Message}";}
        finally{Finish();}
    }
}
