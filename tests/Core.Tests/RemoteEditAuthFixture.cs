using LenovoBiosManager.Core;

internal sealed class RemoteEditAuthFixture:IAuthenticatedSettingSession
{
    public List<string> Calls{get;}=[];
    public bool Reject{get;init;}
    public string Stage(string parameter){Calls.Add("stage");return "Success";}
    public string Authenticate(string parameter){Calls.Add("auth");return Reject?"Access Denied":"Success";}
    public string Save(string? parameter){Calls.Add("save");return "Success";}
    public void Dispose(){}
}
