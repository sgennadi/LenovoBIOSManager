using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

// File selection and the discard prompt alone may be substituted in GUI tests.
internal sealed record PilotAcceptanceDialogs(
    Func<Window,string?> PickManifest,Func<Window,string?> PickEvidence,
    Func<Window,string?> PickFolder,Func<Window,string?> PickSave,Func<Window,bool> ConfirmDiscard)
{
    internal static PilotAcceptanceDialogs Interactive=>new(
        owner=>{var picker=new OpenFileDialog{Filter="Acceptance manifest (*.json)|*.json",CheckFileExists=true};
            return picker.ShowDialog(owner)==true?picker.FileName:null;},
        owner=>{var picker=new OpenFileDialog{Title="Select already redacted evidence (max 8 MiB)",CheckFileExists=true};
            return picker.ShowDialog(owner)==true?picker.FileName:null;},
        owner=>{var picker=new OpenFolderDialog{Title="Choose existing trusted local evidence folder"};
            return picker.ShowDialog(owner)==true?picker.FolderName:null;},
        owner=>{var picker=new SaveFileDialog{Filter="Acceptance manifest (*.json)|*.json",AddExtension=true,
            FileName="Pilot-Acceptance-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
            return picker.ShowDialog(owner)==true?picker.FileName:null;},
        owner=>MessageBox.Show(owner,"Discard the unsaved checklist changes? Evidence files are not deleted.",
            "Pilot Acceptance",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes);
}

// The editor records human claims only. Neither creating a draft nor checking
// local evidence can approve a release or execute any deployment action.
internal sealed class PilotAcceptanceWindow:Window
{
    private sealed class CaseRow:PilotAcceptanceItemEditor
    {
        internal CaseRow(PilotAcceptanceCase c,PilotAcceptanceItem item):base(c,item){}
    }
    private readonly PilotAcceptanceDialogs dialogs;
    private PilotAcceptanceManifest? draft;
    private CaseRow[] rows=[];
    private string? savedPath,savedDigest;
    private bool dirty,busy;
    private CancellationTokenSource? operation;
    private readonly TextBox version=new(){MaxLength=64,Text=ApplicationUpdates.CurrentVersion(typeof(PilotAcceptanceWindow).Assembly)},
        pin=new(){MaxLength=64},folder=new();
    private readonly Button create=Btn("New checklist"),open=Btn("Open..."),reset=Btn("Clear draft"),browse=Btn("Browse..."),
        addEvidence=Btn("Add redacted evidence..."),clearCase=Btn("Reset case"),save=Btn("Save new JSON..."),
        check=Btn("Check saved evidence"),cancel=Btn("Cancel check"),close=Btn("Close");
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,5)},
        requirement=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6)};
    private readonly DataGrid cases=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true};
    private readonly StackPanel editor=new();
    private readonly ComboBox outcome=new(){ItemsSource=new[]{"NotTested","Pass","Fail"}};
    private readonly TextBox tested=new(){MaxLength=48},environment=new(){MaxLength=256},
        notes=new(){MaxLength=2048,TextWrapping=TextWrapping.Wrap,MinHeight=55,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},
        digests=new(){MaxLength=200,TextWrapping=TextWrapping.Wrap,MinHeight=55,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};

    public PilotAcceptanceWindow():this(PilotAcceptanceDialogs.Interactive){}
    internal PilotAcceptanceWindow(PilotAcceptanceDialogs dialogs)
    {
        this.dialogs=dialogs;
        Title="Pilot Acceptance";Width=1060;Height=780;MinWidth=600;MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var h in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Pilot Acceptance",FontSize=24,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Record actual tests only. Local evidence checks never authorize Stable or firmware changes.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5)});
        head.Children.Add(Field("Tested application version",version));
        head.Children.Add(Field("Independent ZIP SHA-256",pin));
        head.Children.Add(Field("Trusted local evidence folder",folder,browse));
        var topActions=new WrapPanel();foreach(var b in new[]{create,open,reset})topActions.Children.Add(b);
        head.Children.Add(topActions);head.Children.Add(summary);
        root.Children.Add(DialogLayout.TopForm(this,head,260));
        var body=new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=155});
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star),MinWidth=260});
        Col("Case","Id",1.6);Col("Outcome","Outcome",1.1);
        body.Children.Add(cases);
        editor.Margin=new Thickness(10,0,0,0);
        requirement.SetBinding(TextBlock.TextProperty,new Binding("Requirement"));
        editor.Children.Add(requirement);
        outcome.SetBinding(ComboBox.SelectedItemProperty,new Binding("Outcome"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
        editor.Children.Add(Field("Outcome",outcome));
        Bind(tested,"Tested");editor.Children.Add(Field("Actual test date/time (ISO 8601, UTC offset)",tested));
        Bind(environment,"Environment");editor.Children.Add(Field("Tested model / OS / server",environment));
        Bind(notes,"Notes");editor.Children.Add(Field("Redacted results / reproduction",notes));
        Bind(digests,"Digests");editor.Children.Add(Field("Evidence SHA-256 (space-separated, max 3)",digests));
        var caseActions=new WrapPanel();caseActions.Children.Add(addEvidence);caseActions.Children.Add(clearCase);editor.Children.Add(caseActions);
        var editorScroll=new ScrollViewer{Content=editor,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Grid.SetColumn(editorScroll,1);body.Children.Add(editorScroll);Grid.SetRow(body,1);root.Children.Add(body);
        var footer=new StackPanel();footer.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};foreach(var b in new[]{save,check,cancel,close})actions.Children.Add(b);
        footer.Children.Add(actions);Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;

        NameScope.SetNameScope(this,new NameScope());
        foreach(var (name,control) in new (string,FrameworkElement)[]{
            ("TestedVersion",version),("ZipPin",pin),("EvidenceFolder",folder),("NewChecklist",create),
            ("OpenChecklist",open),("ClearDraft",reset),("BrowseEvidenceFolder",browse),("Cases",cases),
            ("Outcome",outcome),("TestedTime",tested),("TestEnvironment",environment),("TestNotes",notes),
            ("EvidenceDigests",digests),("AddEvidence",addEvidence),("ResetCase",clearCase),
            ("SaveChecklist",save),("CheckEvidence",check),("CancelCheck",cancel),("CloseChecklist",close),
            ("Summary",summary),("Status",status)})
        {
            control.Name=name;RegisterName(name,control);
            System.Windows.Automation.AutomationProperties.SetAutomationId(control,name);
        }
        create.Click+=(_,_)=>NewDraft();
        open.Click+=async(_,_)=>await OpenAsync();
        reset.Click+=(_,_)=>{if(!busy&&ConfirmDiscard())ClearDraft();};
        browse.Click+=(_,_)=>{if(dialogs.PickFolder(this) is string selected)folder.Text=selected;};
        cases.SelectionChanged+=(_,_)=>{editor.DataContext=cases.SelectedItem;Update();};
        version.TextChanged+=(_,_)=>Update();pin.TextChanged+=(_,_)=>Update();
        folder.TextChanged+=(_,_)=>{status.Text="Evidence location changed; run the check again.";Update();};
        clearCase.Click+=(_,_)=>{if(cases.SelectedItem is CaseRow row)row.Reset();};
        addEvidence.Click+=async(_,_)=>await AddEvidenceAsync();
        save.Click+=async(_,_)=>await SaveAsync();
        check.Click+=async(_,_)=>await CheckAsync();
        cancel.Click+=(_,_)=>{operation?.Cancel();status.Text="Cancelling evidence check...";Update();};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy||!ConfirmDiscard())e.Cancel=true;};
        Update();status.Text="Enter the exact tested version and independently reviewed ZIP digest. Start with a new checklist or open an existing one.";
    }

    private static Button Btn(string text)=>new(){Content=text,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static FrameworkElement Field(string label,FrameworkElement control,Button? button=null)
    {
        var panel=new StackPanel{Margin=new Thickness(0,0,0,5)};
        panel.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,2)});
        var dock=new DockPanel();
        if(button is not null){DockPanel.SetDock(button,Dock.Right);dock.Children.Add(button);}
        dock.Children.Add(control);panel.Children.Add(dock);return panel;
    }
    private static void Bind(TextBox box,string path)=>box.SetBinding(TextBox.TextProperty,
        new Binding(path){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
    private void Col(string title,string path,double width)=>cases.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(path),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    private bool ConfirmDiscard()=>!dirty||dialogs.ConfirmDiscard(this);
    private void Update()
    {
        bool has=draft is not null,idle=!busy,validPins=ApplicationUpdates.ValidVersion(version.Text.Trim())&&WimReadiness.IsSha256(pin.Text.Trim());
        bool hasFolder=!string.IsNullOrWhiteSpace(folder.Text);
        version.IsEnabled=pin.IsEnabled=idle&&!has;
        create.IsEnabled=open.IsEnabled=idle&&!has&&validPins;
        reset.IsEnabled=idle&&has;
        folder.IsEnabled=browse.IsEnabled=idle;
        cases.IsEnabled=idle&&has;
        editor.IsEnabled=idle&&cases.SelectedItem is CaseRow;
        addEvidence.IsEnabled=editor.IsEnabled&&hasFolder;
        save.IsEnabled=idle&&has;
        check.IsEnabled=idle&&has&&!dirty&&savedPath is not null&&savedDigest is not null&&hasFolder;
        cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;
        close.IsEnabled=idle;
        summary.Text=has?$"{rows.Count(r=>r.Outcome=="Pass")} pass claims | {rows.Count(r=>r.Outcome=="Fail")} failures | {rows.Count(r=>r.Outcome=="NotTested")} not tested | "+(dirty?"Unsaved draft":"Saved checklist"):
            "No checklist loaded. Manual acceptance required.";
    }
    private void SetDraft(PilotAcceptanceManifest manifest,string? path,string? digest)
    {
        draft=manifest;
        rows=PilotAcceptance.RequiredCases().Select(c=>new CaseRow(c,manifest.Items.Single(i=>i.Id==c.Id))).ToArray();
        foreach(var row in rows)row.PropertyChanged+=RowChanged;
        savedPath=path;savedDigest=digest;dirty=path is null;
        cases.ItemsSource=rows;cases.SelectedIndex=0;Update();
    }
    private void RowChanged(object? sender,PropertyChangedEventArgs args)
    {
        dirty=true;savedPath=null;savedDigest=null;
        status.Text="Draft changed. Save a new JSON before checking evidence.";Update();
    }
    private void ClearDraft()
    {
        foreach(var row in rows)row.PropertyChanged-=RowChanged;
        draft=null;rows=[];savedPath=null;savedDigest=null;dirty=false;
        cases.ItemsSource=null;editor.DataContext=null;Update();status.Text="Checklist cleared. Existing files retained.";
    }
    private void NewDraft()
    {
        if(busy||draft is not null)return;
        try{SetDraft(PilotAcceptance.Create(version.Text.Trim(),pin.Text.Trim(),DateTimeOffset.UtcNow),null,null);
            status.Text="All cases are NotTested. Record actual results only.";}
        catch(Exception ex){status.Text="Cannot create checklist ("+ex.GetType().Name+").";}
    }
    private async Task OpenAsync()
    {
        if(busy||draft is not null)return;
        if(dialogs.PickManifest(this) is not string path)return;
        string v=version.Text.Trim(),p=pin.Text.Trim();
        busy=true;Update();
        try
        {
            var loaded=await Task.Run(()=>PilotAcceptance.Load(path,v,p,DateTimeOffset.UtcNow));
            SetDraft(loaded.Manifest,path,loaded.Sha256);
            status.Text="Saved checklist loaded. Claims have not been authenticated.";
        }
        catch(Exception ex){status.Text="Cannot load checklist ("+ex.GetType().Name+"); check exact version and digest.";}
        finally{busy=false;Update();}
    }
    private async Task AddEvidenceAsync()
    {
        if(busy||cases.SelectedItem is not CaseRow row)return;
        var existing=row.EvidenceDigests();
        if(existing.Length>=PilotAcceptance.MaxEvidencePerCase||existing.Any(d=>!WimReadiness.IsSha256(d)))
        {status.Text="Enter no more than three valid evidence digests; remove an old digest first.";return;}
        if(dialogs.PickEvidence(this) is not string source)return;
        string target=folder.Text.Trim();busy=true;Update();
        try
        {
            string digest=await Task.Run(()=>PilotAcceptance.StageEvidence(source,target));
            row.Digests=string.Join(" ",existing.Append(digest).Distinct(StringComparer.OrdinalIgnoreCase));
            status.Text="Evidence bytes copied or matched. Content and authenticity still require manual review.";
        }
        catch(Exception ex){status.Text="Evidence not staged ("+ex.GetType().Name+"). Existing files not replaced.";}
        finally{busy=false;Update();}
    }
    private async Task SaveAsync()
    {
        if(busy||draft is null)return;
        PilotAcceptanceManifest manifest;
        try
        {
            manifest=draft with{Items=rows.Select(r=>r.Build()).ToArray()};
            PilotAcceptance.Validate(manifest,manifest.TestedVersion,manifest.TestedZipSha256,DateTimeOffset.UtcNow);
        }
        catch(Exception ex){status.Text="Checklist incomplete: "+(ex is InvalidDataException?ex.Message:ex.GetType().Name);return;}
        if(dialogs.PickSave(this) is not string path)return;
        busy=true;Update();
        try
        {
            string digest=await Task.Run(()=>PilotAcceptance.SaveNew(path,manifest,DateTimeOffset.UtcNow));
            draft=manifest;savedPath=path;savedDigest=digest;dirty=false;
            status.Text="Saved new checklist. Check evidence before manual review.";
        }
        catch(Exception ex){status.Text="Save failed ("+ex.GetType().Name+"). Existing files not overwritten.";}
        finally{busy=false;Update();}
    }
    private async Task CheckAsync()
    {
        if(busy||dirty||draft is null||savedPath is null||savedDigest is null)return;
        string path=savedPath,digest=savedDigest,v=draft.TestedVersion,p=draft.TestedZipSha256,dir=folder.Text.Trim();
        using var cts=new CancellationTokenSource();operation=cts;busy=true;Update();status.Text="Checking saved evidence bytes...";
        try
        {
            var review=await Task.Run(()=>PilotAcceptance.Check(path,v,p,dir,DateTimeOffset.UtcNow,cts.Token));
            if(review.ManifestSha256!=digest)
            {savedPath=null;savedDigest=null;dirty=true;status.Text="Saved manifest changed externally. Save a new copy or reopen it.";return;}
            string pending=string.Join(", ",review.Items.Where(i=>i.EvidenceStatus=="MissingOrChanged").Select(i=>i.Id));
            status.Text=$"{review.Status}: {review.EvidenceVerified}/{review.Items.Length} cases have matched evidence. Manual review required."+
                (pending.Length==0?"":" Missing/changed: "+pending);
        }
        catch(OperationCanceledException){status.Text="Evidence check cancelled; no result accepted.";}
        catch(Exception ex){status.Text="Evidence check unavailable ("+ex.GetType().Name+").";}
        finally{operation=null;busy=false;Update();}
    }
}

internal class PilotAcceptanceItemEditor:INotifyPropertyChanged
{
    private string outcome,tested,environment,notes,digests;
    public string Id{get;}
    public string Requirement{get;}
    public string Outcome{get=>outcome;set=>Set(ref outcome,value);}
    public string Tested{get=>tested;set=>Set(ref tested,value);}
    public string Environment{get=>environment;set=>Set(ref environment,value);}
    public string Notes{get=>notes;set=>Set(ref notes,value);}
    public string Digests{get=>digests;set=>Set(ref digests,value);}
    public event PropertyChangedEventHandler? PropertyChanged;
    internal PilotAcceptanceItemEditor(PilotAcceptanceCase c,PilotAcceptanceItem item)
    {
        Id=c.Id;Requirement=c.Requirement;outcome=item.Outcome;
        tested=item.TestedUtc?.ToString("o",CultureInfo.InvariantCulture)??"";
        environment=item.Environment??"";notes=item.Notes??"";digests=string.Join(" ",item.EvidenceSha256);
    }
    private void Set(ref string field,string? value,[CallerMemberName]string? property=null)
    {
        value??="";if(field==value)return;field=value;PropertyChanged?.Invoke(this,new(property));
    }
    internal string[] EvidenceDigests()=>Digests.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    internal void Reset(){Outcome="NotTested";Tested=Environment=Notes=Digests="";}
    internal PilotAcceptanceItem Build()
    {
        string? Optional(string text)=>string.IsNullOrWhiteSpace(text)?null:text.Trim();
        DateTimeOffset? time=null;
        if(Optional(Tested) is string text)
        {
            string[] formats=["o","yyyy-MM-dd'T'HH:mm:sszzz","yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
                "yyyy-MM-dd'T'HH:mm:ss'Z'","yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];
            if(!DateTimeOffset.TryParseExact(text,formats,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var parsed))
                throw new InvalidDataException(Id+": enter actual test time in ISO 8601 with UTC offset.");
            time=parsed;
        }
        return new(Id,Outcome,time,Optional(Environment),Optional(Notes),EvidenceDigests());
    }
}
