using System.Text.Json;
using System.Text.RegularExpressions;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class BcdCleanup
{
    private static readonly Regex GuidPattern=new(
        @"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public static BcdCleanupReport Inspect(string journal)=>Execute(journal,false);
    public static BcdCleanupReport Cleanup(string journal)=>Execute(journal,true);

    private static BcdCleanupReport Execute(string journal,bool apply)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator required.");
        BcdCleanupReport? report=null;
        var result=OneTimeBcd.WithLock(()=>
        {
            try{report=ExecuteCore(journal,apply);}
            catch(Exception ex){report=new("Blocked",$"{ex.GetType().Name}: {ex.Message}");}
            return new OneTimeWimResult(report.Status,report.Message,report.LoaderId,report.RamdiskId);
        });
        return report??new(result.Status,result.Message);
    }

    private static BcdCleanupReport ExecuteCore(string journal,bool apply)
    {
        journal=Path.GetFullPath(journal);
        BootPathTrust.RequireTrusted(journal,"Operation.json","SystemBCD.backup");
        string intentPath=Path.Combine(journal,"Operation.json");
        using var input=File.OpenRead(intentPath);
        if(input.Length<=0||input.Length>1024*1024)throw new InvalidDataException("Invalid operation journal size.");
        var intent=JsonSerializer.Deserialize<BcdCleanupIntent>(input,Codec.Json)
            ??throw new InvalidDataException("Operation journal unavailable.");
        if(!BcdCleanupPolicy.ValidIntent(intent)||!Path.GetFileName(journal).Equals(
            "LiveBoot-"+intent.LoaderId.ToString("N"),StringComparison.OrdinalIgnoreCase)||
            !string.Equals(Path.GetFullPath(intent.Directory),Path.GetDirectoryName(journal),StringComparison.OrdinalIgnoreCase))
            return new("Blocked","Journal identity or staging path mismatch.");
        // Never delete while a firmware or Windows one-time boot is pending.
        var firmwareReason=WimReadiness.FirmwareBlockReason(FirmwareBootReader.Read());
        if(firmwareReason is not null)return new("Blocked",firmwareReason,intent.LoaderId,intent.RamdiskId);
        string work=Path.Combine(journal,"Cleanup-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string log=Path.Combine(work,"Cleanup.log");
        var initial=Check(null,log,intent);
        if(!apply||initial.Report.Status!="Eligible")return initial.Report;
        string backup=Path.Combine(work,"SystemBCD.backup");
        bool attempted=false;
        try
        {
            OneTimeBcd.Run(null,log,"/export",backup);
            if(!File.Exists(backup)||new FileInfo(backup).Length<=0)throw new IOException("BCD backup missing.");
            var fresh=Check(null,log,intent);
            if(fresh.Report.Status!="Eligible"||!OneTimeBcdPolicy.SamePermanentState(initial.State,fresh.State)||
                !BcdCleanupPolicy.SameGraphExcept(initial.Graph,fresh.Graph)||initial.Current!=fresh.Current||
                WimReadiness.FirmwareBlockReason(FirmwareBootReader.Read()) is not null)
                return new("Blocked","BCD or firmware changed during cleanup preparation.",intent.LoaderId,intent.RamdiskId,Backup:backup);
            attempted=true;
            DeletePair(null,log,intent,fresh.State,fresh.Graph,fresh.Current);
            return new("Cleaned","Both private BCD objects removed. Other reference relationships and permanent boot state verified. Images and journals retained.",intent.LoaderId,intent.RamdiskId,Backup:backup);
        }
        catch(Exception ex)
        {
            return new(attempted?"UnknownWriteState":"Blocked",
                $"{ex.GetType().Name}: {ex.Message}. No automatic import or retry.",intent.LoaderId,intent.RamdiskId,Backup:backup);
        }
    }

    private sealed record Snapshot(BcdBootState State,BcdGraph Graph,Guid? Current,BcdCleanupReport Report);
    private static Snapshot Check(string? store,string log,BcdCleanupIntent intent,Guid? offlineCurrent=null)
    {
        var state=store is null?BcdBootStateReader.ReadSystem():BcdBootStateReader.Read(store);
        var graph=BcdGraphReader.Read(store);
        Guid? current=store is null?Current(log,graph):offlineCurrent;
        return new(state,graph,current,BcdCleanupPolicy.Evaluate(intent,state,graph,current));
    }
    private static Guid? Current(string log,BcdGraph graph)
    {
        if(!graph.Complete)return null;
        string text=OneTimeBcd.Run(null,log,"/enum","{current}","/v");
        // The first GUID in the identifier row is locale-independent. To avoid
        // assuming a localized label or output order, require exactly one known
        // BCD loader identity in the output, verified by a second enumeration.
        var candidates=GuidPattern.Matches(text).Select(m=>Guid.Parse(m.Value))
            .Distinct().Where(id=>graph.Objects.Any(o=>o.Id==id&&o.Type==0x10200003u)).ToArray();
        if(candidates.Length!=1)return null;
        var id=candidates[0];
        string exact=OneTimeBcd.Run(null,log,"/enum",id.ToString("B"),"/v");
        return string.Equals(text.Trim(),exact.Trim(),StringComparison.Ordinal)?id:null;
    }
    private static void DeletePair(string? store,string log,BcdCleanupIntent intent,
        BcdBootState before,BcdGraph graph,Guid? current)
    {
        // Never use BCDEdit's automatic reference cleanup, which could alter
        // unrelated objects. Delete the private loader before its RAM disk.
        OneTimeBcd.Run(store,log,"/delete",intent.LoaderId.ToString("B"),"/nocleanup");
        var middle=store is null?BcdBootStateReader.ReadSystem():BcdBootStateReader.Read(store);
        var midGraph=BcdGraphReader.Read(store);
        if(!OneTimeBcdPolicy.SamePermanentState(before,middle)||middle.BootSequence.Length!=0||
            !BcdCleanupPolicy.SameGraphExcept(graph,midGraph,intent.LoaderId)||
            midGraph.Objects.Any(o=>o.References.Contains(intent.RamdiskId))||
            (store is null&&(Current(log,midGraph)!=current||
                WimReadiness.FirmwareBlockReason(FirmwareBootReader.Read()) is not null)))
            throw new IOException("Intermediate reference or boot state changed; RAM disk retained.");
        OneTimeBcd.Run(store,log,"/delete",intent.RamdiskId.ToString("B"),"/nocleanup");
        var after=store is null?BcdBootStateReader.ReadSystem():BcdBootStateReader.Read(store);
        var endGraph=BcdGraphReader.Read(store);
        if(!OneTimeBcdPolicy.SamePermanentState(before,after)||after.BootSequence.Length!=0||
            !BcdCleanupPolicy.SameGraphExcept(graph,endGraph,intent.LoaderId,intent.RamdiskId)||
            (store is null&&Current(log,endGraph)!=current))
            throw new IOException("Final cleanup readback mismatch.");
    }

    internal static void ExerciseOffline(string store,string log,string wim,string sdi,Guid current)
    {
        if(string.IsNullOrWhiteSpace(store)||!File.Exists(store))
            throw new ArgumentException("Explicit disposable offline store required.");
        var loader=Guid.NewGuid();var ram=Guid.NewGuid();
        var intent=new BcdCleanupIntent(2,loader,ram,Path.GetDirectoryName(wim)!);
        foreach(var command in WimBcdPlan.BuildOneTimeObjects(wim,sdi,loader,ram))OneTimeBcd.Run(store,log,command);
        var snapshot=Check(store,log,intent,current);
        if(snapshot.Report.Status!="Eligible")
            throw new IOException("Offline cleanup preflight: "+snapshot.Report.Message+" "+string.Join("; ",snapshot.Graph.Warnings));
        DeletePair(store,log,intent,snapshot.State,snapshot.Graph,current);
        if(Check(store,log,intent,current).Report.Status!="AlreadyAbsent")
            throw new IOException("Offline cleanup not idempotent.");
    }
}
