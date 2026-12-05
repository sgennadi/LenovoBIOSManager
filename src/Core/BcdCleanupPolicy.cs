namespace LenovoBiosManager.Core;

public sealed record BcdGraphObject(Guid Id,uint Type,string? Description,string? Path,
    Guid[] References);
public sealed record BcdGraph(bool Complete,BcdGraphObject[] Objects,string[] Warnings);
public sealed record BcdCleanupIntent(int Schema,Guid LoaderId,Guid RamdiskId,string Directory);
public sealed record BcdCleanupReport(string Status,string Message,Guid? LoaderId=null,Guid? RamdiskId=null,
    Guid[]? ReferencingObjects=null,string? Backup=null);
public static class BcdCleanupPolicy
{
    public static bool ValidIntent(BcdCleanupIntent intent)=>
        intent.Schema==2&&IsRandomId(intent.LoaderId)&&IsRandomId(intent.RamdiskId)&&
        intent.LoaderId!=intent.RamdiskId&&!string.IsNullOrWhiteSpace(intent.Directory);
    private static bool IsRandomId(Guid id)
    {
        string n=id.ToString("N");
        return n[12]=='4'&&n[16] is '8' or '9' or 'a' or 'b';
    }
    public static BcdCleanupReport Evaluate(BcdCleanupIntent intent,BcdBootState state,BcdGraph graph,Guid? current)
    {
        BcdCleanupReport Block(string message,Guid[]? references=null)=>
            new("Blocked",message,intent.LoaderId,intent.RamdiskId,references);
        if(!ValidIntent(intent))return Block("Unsupported or invalid operation journal.");
        if(!graph.Complete||graph.Warnings.Length!=0||graph.Objects.Select(o=>o.Id).Distinct().Count()!=graph.Objects.Length)
            return Block("BCD reference graph incomplete.");
        string? boot=WimReadiness.BcdBlockReason(state);
        if(boot is not null)return Block(boot);
        if(current is null||current==Guid.Empty||current==intent.LoaderId||current==intent.RamdiskId)
            return Block("Current Windows boot entry unknown or is a cleanup target.");
        if(!graph.Objects.Any(o=>o.Id==current)||!graph.Objects.Any(o=>o.Id==state.DefaultEntry)||
            state.DisplayOrder.Any(id=>!graph.Objects.Any(o=>o.Id==id)))
            return Block("Boot manager references an object missing from the graph.");
        if(state.DisplayOrder.Any(id=>id==intent.LoaderId||id==intent.RamdiskId)||
            state.DefaultEntry==intent.LoaderId||state.DefaultEntry==intent.RamdiskId)
            return Block("A cleanup target belongs to the permanent boot menu.");
        var loader=graph.Objects.SingleOrDefault(o=>o.Id==intent.LoaderId);
        var ram=graph.Objects.SingleOrDefault(o=>o.Id==intent.RamdiskId);
        if(loader is null&&ram is null)return new("AlreadyAbsent","Both private objects are absent.",intent.LoaderId,intent.RamdiskId);
        if(loader is null||ram is null)return Block("Only one object exists; manual inspection required.");
        if(loader.Type!=0x10200003u||ram.Type!=0x30000000u||
            loader.Description!=WimBcdPlan.OneTimeDescription(loader.Id)||
            !string.Equals(loader.Path,@"\Windows\System32\winload.efi",StringComparison.OrdinalIgnoreCase)||
            ram.Description!=WimBcdPlan.OneTimeRamDescription(ram.Id)||
            !loader.References.Contains(ram.Id)||ram.References.Length!=0||
            loader.References.Any(id=>id!=ram.Id))
            return Block("Exact private loader/RAM-disk identity or reference relationship not verified.");
        var incoming=graph.Objects.Where(o=>o.Id!=loader.Id&&
            (o.References.Contains(loader.Id)||o.References.Contains(ram.Id))).Select(o=>o.Id).ToArray();
        if(incoming.Length>0)return Block("Other objects reference a cleanup target.",incoming);
        return new("Eligible","Both private entries are unreferenced outside their own pair. No deletion performed.",loader.Id,ram.Id);
    }
    public static bool SameGraphExcept(BcdGraph before,BcdGraph after,params Guid[] removed)
    {
        if(!before.Complete||!after.Complete||before.Warnings.Length!=0||after.Warnings.Length!=0)return false;
        var expected=before.Objects.Where(o=>!removed.Contains(o.Id)).OrderBy(o=>o.Id).ToArray();
        var actual=after.Objects.OrderBy(o=>o.Id).ToArray();
        if(expected.Length!=actual.Length)return false;
        for(int i=0;i<expected.Length;i++)
        {
            var a=expected[i];var b=actual[i];
            if(a.Id!=b.Id||a.Type!=b.Type||a.Description!=b.Description||a.Path!=b.Path||
                !a.References.OrderBy(x=>x).SequenceEqual(b.References.OrderBy(x=>x)))return false;
        }
        return true;
    }
}
