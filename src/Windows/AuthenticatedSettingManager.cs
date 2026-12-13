using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class AuthenticatedSettingManager
{
    public static ApplyResult Apply(Inventory approved,Change change,string password)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required.");
        return new AuthenticatedSettingService(new WmiProvider(),mode=>new Session(mode))
            .Apply(approved,change,password,WmiProvider.BackupDirectory);
    }
    public static ApplyResult ApplyDesktop(Inventory approved,Change change,string password)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required.");
        return new DesktopSettingService(new WmiProvider(),mode=>new Session(mode))
            .Apply(approved,change,password,WmiProvider.BackupDirectory);
    }
    public static ProfileApplyResult ApplyProfile(SmartProfile profile,SmartProfilePlan approved,Inventory inventory,string password,string? backupDirectory=null)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required.",0,false);
        return new ProfileApplyService(new WmiProvider()).ApplyAuthenticated(profile,approved,inventory,password,
            backupDirectory??WmiProvider.BackupDirectory,mode=>new Session(mode));
    }
    public static LocalSettingBatchSnapshot ReviewBatch(Inventory inventory,IEnumerable<string> names)
    {
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Administrator required.");
        return new LocalSettingBatch(new WmiProvider(),mode=>new Session(mode)).Review(inventory,names);
    }

    public static ProfileApplyResult ApplyBatch(LocalSettingBatchSnapshot approved,IReadOnlyList<Change> changes,string? password)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required.",0,false);
        return new LocalSettingBatch(new WmiProvider(),mode=>new Session(mode)).Apply(approved,changes,password,WmiProvider.BackupDirectory);
    }

    private sealed class Session:IAuthenticatedSettingSession
    {
        private BoundMethod? stage,auth,save;
        public Session(string mode)
        {
            if(mode is not ("Opcode" or "Legacy" or "NoPassword"))throw new InvalidOperationException("Unknown mode.");
            try
            {
                stage=BoundMethod.Open("Lenovo_SetBiosSetting","SetBiosSetting",true);
                if(mode=="Opcode")auth=BoundMethod.Open("Lenovo_WmiOpcodeInterface","WmiOpcodeInterface",true);
                save=BoundMethod.Open("Lenovo_SaveBiosSettings","SaveBiosSettings",mode=="Legacy");
            }
            catch{Dispose();throw;}
        }
        public string Stage(string parameter)=>stage!.Invoke(parameter);
        public string Authenticate(string parameter)=>auth!.Invoke(parameter);
        public string Save(string? parameter)=>save!.Invoke(parameter);
        public void Dispose(){save?.Dispose();auth?.Dispose();stage?.Dispose();}
    }
    private sealed class BoundMethod(ManagementObject instance,string method,string? parameter):IDisposable
    {
        internal static BoundMethod Open(string cls,string method,bool requiresArgument)
        {
            var scope=new ManagementScope(@"root\wmi",new ConnectionOptions{
                Authentication=AuthenticationLevel.PacketPrivacy,Impersonation=ImpersonationLevel.Impersonate});
            using var search=new ManagementObjectSearcher(scope,new ObjectQuery($"SELECT * FROM {cls}"),
                new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(25)});
            using var rows=search.Get();
            if(rows.Count!=1)throw new InvalidOperationException("Expected one method instance.");
            foreach(ManagementObject instance in rows)
            {
                try
                {
                    using var schema=instance.GetMethodParameters(method);
                    var props=schema?.Properties.Cast<PropertyData>().ToArray()??[];
                    if(props.Length==0&&!requiresArgument)return new(instance,method,null);
                    if(props.Length!=1||!props[0].Name.Equals("parameter",StringComparison.OrdinalIgnoreCase)||
                        props[0].Type!=CimType.String||props[0].IsArray)
                        throw new InvalidOperationException("Unexpected firmware method schema.");
                    return new(instance,method,props[0].Name);
                }
                catch{instance.Dispose();throw;}
            }
            throw new InvalidOperationException("Method instance unavailable.");
        }
        internal string Invoke(string? argument)
        {
            using var input=instance.GetMethodParameters(method);
            if(parameter is not null)
            {
                if(input is null)throw new InvalidOperationException("Method schema changed.");
                input[parameter]=argument??"";
            }
            else if(argument is not null)throw new InvalidOperationException("Method argument unavailable.");
            try
            {
                using var result=instance.InvokeMethod(method,input,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
                var value=result?.Properties.Cast<PropertyData>().FirstOrDefault(p=>
                    p.Name.Equals("return",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("ReturnValue",StringComparison.OrdinalIgnoreCase))?.Value;
                // Do not return raw provider output to the GUI or backup.
                return FirmwareAuthentication.Normalize(value);
            }
            finally
            {
                if(parameter is not null&&input is not null)
                    try{input[parameter]="";}catch{}
            }
        }
        public void Dispose()=>instance.Dispose();
    }
}
