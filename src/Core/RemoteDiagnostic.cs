namespace LenovoBiosManager.Core;

public enum RemoteCheck { NotTested, Confirmed, Denied, NoResponse, Unavailable, Mismatch, Partial, Empty, Blocked, Unknown }
public enum RemoteMaker { NotTested, Lenovo, Other, Unknown }
public enum RemoteLayer { Target, WindowsWmi, Identity, LenovoNamespace, BiosSettings, Metadata }

// Evidence from the actual WMI operation, not a ping inference or a parsed
// provider error string. All states are observations, never write permission.
public sealed record RemoteDiagnostic(DateTimeOffset CheckedUtc)
{
    public RemoteCheck Target{get;init;}
    public RemoteNetworkObservation? Network{get;init;}
    public RemoteCheck WindowsWmi{get;init;}
    public RemoteCheck Identity{get;init;}
    public RemoteMaker Manufacturer{get;init;}
    public RemoteCheck LenovoNamespace{get;init;}
    public RemoteCheck BiosSettings{get;init;}
    public RemoteLayer? FailureLayer{get;init;}
    public string? FailureStage{get;init;}
    public int? HResult{get;init;}

    public static string Label(RemoteCheck check)=>check switch
    {
        RemoteCheck.NotTested=>"Not tested",
        RemoteCheck.Confirmed=>"Confirmed",
        RemoteCheck.Denied=>"Access denied",
        RemoteCheck.NoResponse=>"No response",
        RemoteCheck.Unavailable=>"Unavailable",
        RemoteCheck.Mismatch=>"Mismatch",
        RemoteCheck.Partial=>"Partial",
        RemoteCheck.Empty=>"No values returned",
        RemoteCheck.Blocked=>"Blocked",
        _=>"Unknown"
    };
    public string BiosLabel=>BiosSettings==RemoteCheck.Confirmed?"Readable":Label(BiosSettings);
    public string Summary=>(Network is null?"":Network.Summary+" | ")+"Windows WMI: "+Label(WindowsWmi)+" | Identity: "+Label(Identity)+
        " | Manufacturer: "+(Manufacturer==RemoteMaker.NotTested?"Not tested":Manufacturer.ToString())+
        " | Lenovo WMI: "+Label(LenovoNamespace)+" | BIOS: "+BiosLabel;

    public static RemoteCheck Classify(int code)=>unchecked((uint)code) switch
    {
        0x80070005 or 0x80041003 or 0x80041062 or 0x8007052E or 0x8009030C=>RemoteCheck.Denied,
        0x800706BA or 0x800706BE or 0x800705B4=>RemoteCheck.NoResponse,
        0x80090322=>RemoteCheck.Mismatch,
        0x8009030E or 0x8004100E or 0x80041010 or 0x80041064=>RemoteCheck.Unavailable,
        _=>RemoteCheck.Unknown
    };
    public RemoteDiagnostic Failed(RemoteLayer layer,string stage,int code)
    {
        var state=Classify(code);
        var result=layer switch
        {
            RemoteLayer.Target=>this with{Target=state},
            RemoteLayer.WindowsWmi=>this with{WindowsWmi=state},
            RemoteLayer.Identity=>this with{Identity=state},
            RemoteLayer.LenovoNamespace=>this with{LenovoNamespace=state},
            RemoteLayer.BiosSettings=>this with{BiosSettings=state},
            _=>this
        };
        // A settings/connection failure is more relevant than an optional
        // metadata failure. Keep the first failure within the same priority.
        return FailureLayer is null||FailureLayer==RemoteLayer.Metadata&&layer!=RemoteLayer.Metadata?
            result with{FailureLayer=layer,FailureStage=stage,HResult=code}:result;
    }
    public string Recommendation
    {
        get
        {
            if(HResult is int code)return RemoteWmiDiagnostics.Describe(FailureStage??"Remote query",code);
            if(Network?.BlockingStatus is not null)return Network.Recommendation;
            if(Target==RemoteCheck.Blocked||Target==RemoteCheck.Unavailable||Target==RemoteCheck.Mismatch)
                return "Check the exact target name, domain scope and forward/reverse DNS. No WMI connection was attempted.";
            if(Identity==RemoteCheck.Mismatch)return "Check the AD computer account and actual Windows hostname/domain. Do not use this result for firmware operations.";
            if(Manufacturer==RemoteMaker.Other)return "Non-Lenovo computer; Lenovo firmware queries are not applicable.";
            if(Manufacturer==RemoteMaker.Unknown)return "Manufacturer was not established. Verify the target's hardware identity before firmware review.";
            if(BiosSettings==RemoteCheck.Empty||BiosSettings==RemoteCheck.Partial)
                return "Review the provider's returned rows and supported Lenovo WMI interfaces. Incomplete inventory is not write approval.";
            if(BiosSettings==RemoteCheck.Confirmed)
                return "Settings were returned by the remote provider. Review inventory warnings and timestamp. Remote changes are not supported.";
            if(LenovoNamespace==RemoteCheck.Confirmed)
                return "Namespace opened; select Read BIOS to test actual settings access.";
            return "Review the observed stages. A missing response is not proof that the computer is offline.";
        }
    }
    public string Detail=>Summary+"\nChecked: "+CheckedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+
        "\n"+Recommendation+"\n"+(Network is null?"Network reachability was not tested independently.":
            Network.Detail+" DNS/TCP alone does not authenticate a computer or establish WMI access.")+" Read-only; no authentication fallback.";
}
