namespace LenovoBiosManager.Core;

public sealed record BcdEntryIdentity(Guid Id,bool Known,string? Description,string? Path,string Note)
{
    public bool ApplicationMarker => Known &&
        string.Equals(Description,WimBcdPlan.OneTimeDescription(Id),StringComparison.Ordinal) &&
        string.Equals(Path,@"\Windows\System32\winload.efi",StringComparison.OrdinalIgnoreCase);
}
public sealed record WimPendingStatus(string Status,Guid[] BootSequence,Guid? DefaultEntry,
    bool CanCancel,string? Description,string Message);

public static class OneTimeBcdPolicy
{
    public static WimPendingStatus Describe(BcdBootState state,BcdEntryIdentity? entry)
    {
        if(!state.Known||state.Warnings.Length!=0)
            return new("Unknown",state.BootSequence,state.DefaultEntry,false,null,
                "Could not reliably read the Windows boot manager. "+string.Join("; ",state.Warnings));
        if(state.PersistBootSequence)
            return new("Persistent",state.BootSequence,state.DefaultEntry,false,null,"Persistent boot sequence is outside the one-time pilot.");
        if(state.BootSequence.Length==0)
            return new("Idle",[],state.DefaultEntry,false,null,"No Windows BootSequence is scheduled.");
        if(state.BootSequence.Length!=1||entry is null||entry.Id!=state.BootSequence[0])
            return new("OtherPending",state.BootSequence,state.DefaultEntry,false,null,"Another or multiple pending boot entries; preserved.");
        string? reason=CanCancel(state,entry.Id,entry.ApplicationMarker);
        return new(reason is null?"ApplicationPending":"OtherPending",state.BootSequence,state.DefaultEntry,
            reason is null,entry.Description,reason??"Application one-time loader is pending. Boot success is not established.");
    }

    public static bool SamePermanentState(BcdBootState before,BcdBootState after)=>
        before.Known&&after.Known&&before.Warnings.Length==0&&after.Warnings.Length==0&&
        before.DefaultEntry==after.DefaultEntry&&before.DisplayOrder.SequenceEqual(after.DisplayOrder)&&
        before.PersistBootSequence==after.PersistBootSequence;

    public static string? CanSchedule(BcdBootState state,Guid target)
    {
        var reason=WimReadiness.BcdBlockReason(state);
        if(reason is not null)return reason;
        if(target==Guid.Empty||state.DisplayOrder.Contains(target)||state.DefaultEntry==target)
            return "Target must be a new non-menu loader.";
        return null;
    }

    public static string? CanCancel(BcdBootState state,Guid target,bool applicationMarker)
    {
        if(!state.Known||state.Warnings.Length!=0||state.PersistBootSequence)
            return "BCD state incomplete or sequence is persistent.";
        if(target==Guid.Empty||state.DefaultEntry==target||state.DisplayOrder.Contains(target))
            return "Refusing to cancel a default or permanent menu entry.";
        if(!applicationMarker)return "The entry does not have the exact application marker.";
        if(!state.BootSequence.SequenceEqual(new[]{target}))
            return "The expected entry is not the sole pending boot sequence.";
        return null;
    }
}
