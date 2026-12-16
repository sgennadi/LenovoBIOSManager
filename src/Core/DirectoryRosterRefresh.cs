namespace LenovoBiosManager.Core;

public sealed record RosterScope(string Owner,string Controller,Guid Invocation,string Domain,string BaseDn,string Prefix);

public sealed class DirectoryRosterRefresh
{
    private readonly RosterScope scope;
    private readonly Dictionary<Guid,DirectoryComputer> byId;
    private DirectoryRosterRefresh(RosterScope scope,Dictionary<Guid,DirectoryComputer> byId)
    {this.scope=scope;this.byId=byId;}

    public static DirectoryRosterRefresh? Capture(RosterScope scope,DirectoryInventoryReport report)
    {
        if(scope.Invocation==Guid.Empty||string.IsNullOrEmpty(scope.Owner)||report.Status!="Complete"||
            report.Controller!=scope.Controller||report.Domain!=scope.Domain||report.BaseDn!=scope.BaseDn||
            report.Computers is not {Length:<=DirectoryInventoryPolicy.MaxRosterComputers} rows)return null;
        var map=new Dictionary<Guid,DirectoryComputer>(rows.Length);
        foreach(var row in rows)
            if(row.ObjectGuid is not Guid id||id==Guid.Empty||row.UsnChanged is not >0||!map.TryAdd(id,row))return null;
        return new(scope,map);
    }

    public bool Matches(RosterScope current)=>scope==current;
    public DirectoryInventoryReport? Reconcile(RosterScope current,DirectoryInventoryReport membership,
        Func<Guid[],DirectoryInventoryReport> fetch)
    {
        if(!Matches(current)||Capture(current,membership) is not { } live)return null;
        var rows=new List<DirectoryComputer>(live.byId.Count);
        var changed=new List<Guid>();
        foreach(var (id,key) in live.byId)
        {
            if(byId.TryGetValue(id,out var old)&&old.UsnChanged==key.UsnChanged&&
                old.DistinguishedName==key.DistinguishedName)rows.Add(old);
            else changed.Add(id);
        }
        // Avoid many small round trips after a large change.
        if(changed.Count>500)return null;
        foreach(var batch in changed.Chunk(100))
        {
            if(Capture(current,fetch(batch)) is not { } delta||delta.byId.Count!=batch.Length)return null;
            foreach(var id in batch)
            {
                var key=live.byId[id];
                if(!delta.byId.TryGetValue(id,out var row)||row.UsnChanged!=key.UsnChanged||
                    row.DistinguishedName!=key.DistinguishedName)return null;
                rows.Add(row);
            }
        }
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(rows.Any(r=>DirectoryInventoryPolicy.ValidFqdn(r.DnsHostName)&&!names.Add(r.DnsHostName)))return null;
        int removed=byId.Keys.Count(id=>!live.byId.ContainsKey(id));
        return membership with{
            Message=$"AD refresh. {rows.Count-changed.Count:N0} unchanged, {changed.Count:N0} added or updated, {removed:N0} left the scope.",
            Computers=rows.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase)
                .ThenBy(r=>r.DistinguishedName,StringComparer.OrdinalIgnoreCase).ToArray()};
    }
}
