namespace LenovoBiosManager.Core;

// Immutable summary of the four access states displayed by the Computers view.
// All other states remain distinct on individual rows and in filters.
public readonly record struct RosterAccessCounts(int Online,int NoAccess,int NoResponse,int NotChecked)
{
    public static RosterAccessCounts From(IEnumerable<string> states)
    {
        RosterAccessCounts counts=default;
        foreach(var state in states)counts=counts.Add(state,1);
        return counts;
    }

    public RosterAccessCounts Change(string previous,string current)=>
        previous==current?this:Add(previous,-1).Add(current,1);

    private RosterAccessCounts Add(string state,int delta)=>state switch
    {
        "Online"=>this with{Online=Online+delta},
        "No access"=>this with{NoAccess=NoAccess+delta},
        "No response"=>this with{NoResponse=NoResponse+delta},
        "Not checked"=>this with{NotChecked=NotChecked+delta},
        _=>this
    };
}
