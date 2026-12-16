namespace LenovoBiosManager.Core;

// View-local, single-entry cache over an immutable AD roster snapshot.
// Live access, manufacturer and time-dependent activity filters are deliberately
// excluded. The source and returned arrays are treated as read-only.
public sealed class DirectoryStaticFilterCache<TRow>(Func<TRow,DirectoryComputer> computer)
{
    private TRow[]? source;
    private TRow[]? matches;
    private (string Query,string Os,string Account) key;

    public TRow[] Get(TRow[] roster,string query,string os,string account)
    {
        var next=(query.Trim(),os,account);
        if(ReferenceEquals(source,roster)&&key==next&&matches is not null)return matches;
        TRow[] result=next.Item1.Length==0&&os=="All OS"&&account=="All accounts"
            ?roster:roster.Where(row=>DirectoryAccess.Matches(computer(row),"",next.Item1,os,account,"All statuses")).ToArray();
        source=roster;key=next;matches=result;
        return result;
    }

    public void Clear(){source=null;matches=null;key=default;}
}
