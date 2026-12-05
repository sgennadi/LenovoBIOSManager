namespace LenovoBiosManager.Core;

public static class OneTimeBcdPolicy
{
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
