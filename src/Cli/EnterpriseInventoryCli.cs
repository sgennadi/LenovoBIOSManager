using System.Globalization;
using System.Text.Json;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

internal static class EnterpriseInventoryCli
{
    private static bool Controller(string dc)=>dc.Equals("auto",StringComparison.OrdinalIgnoreCase)||DirectoryInventoryPolicy.ValidFqdn(dc);
    private static string Prefix(string value)=>value=="-"?"":DirectoryInventoryPolicy.ValidPrefix(value)?value:
        throw new ArgumentException("Use a literal computer prefix or - for all.");
    private static bool Dn(string dn)=>dn.Length is >0 and <=2048&&!dn.Any(char.IsControl);
    private static Guid Id(string text)=>Guid.TryParse(text,out var id)&&id!=Guid.Empty?id:
        throw new ArgumentException("Valid saved job GUID required.");
    private static int Number(string text,int min,int max)=>int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&
        n>=min&&n<=max?n:throw new ArgumentException("Numeric argument out of range.");
    private static void Print(object data)=>Console.WriteLine(JsonSerializer.Serialize(data,Codec.Json));

    internal static async Task<int> RunAsync(string[] args)
    {
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            if(args is ["enterprise-inventory-list",var domain,var baseDn,var prefix,"--silent"]&&
                DirectoryInventoryPolicy.ValidFqdn(domain)&&Dn(baseDn)&&
                DirectoryInventoryPolicy.ValidSearchBase(baseDn,string.Join(",",domain.Split('.').Select(x=>"DC="+x))))
            {
                string p=Prefix(prefix);
                var store=RemoteBiosInventory.OpenEnterpriseStore();
                Print(new{Status="Complete",Jobs=store.List(RemoteBiosInventory.EnterpriseOwnerKey(),domain,baseDn,p)});
                return 0;
            }
            if(args is ["enterprise-inventory-plan",var dc,var scope,var planPrefix,"--silent"]&&Controller(dc)&&Dn(scope))
            {
                string p=Prefix(planPrefix);
                var store=RemoteBiosInventory.OpenEnterpriseStore();
                var job=await RemoteBiosInventory.PlanEnterpriseAsync(store,dc,scope,p,cancellation.Token);
                Print(new{Status="Queued",Job=job});return 0;
            }
            if(args is ["enterprise-inventory-run",var runId,var controller,var degree,"--silent"]&&Controller(controller))
            {
                Guid id=Id(runId);int parallel=Number(degree,1,RemoteBatchInventory.MaxParallelism);
                var store=RemoteBiosInventory.OpenEnterpriseStore();
                var result=await RemoteBiosInventory.RunEnterpriseAsync(store,id,controller,parallel,null,cancellation.Token);
                Print(result);return cancellation.IsCancellationRequested?130:result.Job.Pending>0||result.Job.Other>0?3:0;
            }
            if(args is ["enterprise-inventory-status",var statusId,"--silent"])
            {
                Guid id=Id(statusId);var store=RemoteBiosInventory.OpenEnterpriseStore();
                Print(RemoteBiosInventory.RequireEnterpriseJob(store,id));return 0;
            }
            if(args is ["enterprise-inventory-results",var resultId,var offset,var count,"--silent"])
            {
                Guid id=Id(resultId);int first=Number(offset,0,EnterpriseInventoryStore.MaxTargets-1),
                    limit=Number(count,1,EnterpriseInventoryStore.MaxResultPage);
                var store=RemoteBiosInventory.OpenEnterpriseStore();
                var job=RemoteBiosInventory.RequireEnterpriseJob(store,id);
                Print(new{Job=job,Offset=first,Rows=store.Rows(id,first,limit)});return 0;
            }
            throw new ArgumentException("Invalid enterprise inventory command. Use --help.");
        }
        catch(OperationCanceledException){Print(new{Status="Paused",Message="Existing checkpoints retained."});return 130;}
        catch(Exception ex)
        {
            Print(new{Status="Blocked",Message=ex.GetType().Name+": "+RemoteWmiDiagnostics.SingleLine(ex.Message)});
            return 2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
