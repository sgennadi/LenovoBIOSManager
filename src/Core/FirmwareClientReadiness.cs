namespace LenovoBiosManager.Core;

public sealed record FirmwareClientDecision(string Status,string Message,int ExitCode);

public static class FirmwareClientReadiness
{
    private static readonly string[] Required=["Hardware","Power","BitLocker","Pending restart","UEFI","Windows boot manager"];

    // This is an observation, never an installation or reboot authorization.
    public static FirmwareClientDecision Evaluate(string cacheStatus,string? comparison,FirmwareReadinessReport? diagnostics)
    {
        if(cacheStatus=="Cancelled")return new("Cancelled","Read-only verification cancelled.",130);
        if(cacheStatus!="VerifiedForReview")
            return new("Blocked","The matching local cache package has not passed current verification.",2);
        var checks=diagnostics?.Checks;
        if(checks is null||checks.Length!=Required.Length+1||checks.Any(c=>c is null)||
            Required.Any(name=>checks.Count(c=>c.Name==name)!=1)||
            checks.Count(c=>c.Name=="Vendor prerequisites"&&c.Status=="Review")!=1||
            checks.Any(c=>c.Status is not ("Observed" or "Review" or "Blocked")))
            return new("Blocked","Required local diagnostic observations are missing or invalid.",2);
        if(checks.Any(c=>c.Status=="Blocked"))
            return new("Blocked","One or more local diagnostics are blocked.",2);
        if(Required.Any(name=>checks.Single(c=>c.Name==name).Status!="Observed"))
            return new("ManualReview","Unresolved local diagnostic observations require review.",3);
        return comparison switch
        {
            "Higher revision (review)"=>new("CandidateForReview","Verified cache, matching local catalog and preliminary diagnostics. Independently review vendor prerequisites and exact applicability before any installation.",0),
            "Same image code" or "Lower revision (review)" or "Different image family"=>
                new("NotCandidate","No recognized higher revision in the same image family. This does not establish firmware compliance.",3),
            _=>new("ManualReview","Version ordering cannot be established by the supported comparison policy.",3)
        };
    }
}
