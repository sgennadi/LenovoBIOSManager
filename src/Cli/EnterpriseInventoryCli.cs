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
        // SCM processes need not have a console. Let the Windows host own
        // cancellation; do not hook Console.CancelKeyPress in this mode.
        if(args is ["enterprise-inventory-service",var serviceId,var serviceDc,var serviceWorkers,"--silent"])
        {
            try
            {
                var request=new EnterpriseInventoryWorkerRequest(Id(serviceId),serviceDc,Number(serviceWorkers,1,RemoteBatchInventory.MaxParallelism));
                return await EnterpriseInventoryService.HostAsync(request);
            }
            catch(Exception ex)
            {
                Print(new{Status="Blocked",Message=ex.GetType().Name+": "+RemoteWmiDiagnostics.SingleLine(ex.Message)});
                return 2;
            }
        }
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            if(args is ["enterprise-inventory-service-check",var checkId,var checkDc,var checkWorkers,"--silent"])
            {
                var request=new EnterpriseInventoryWorkerRequest(Id(checkId),checkDc,Number(checkWorkers,1,RemoteBatchInventory.MaxParallelism));
                var job=EnterpriseInventoryService.Check(request);
                Print(new{Status=job.Pending==0?"AlreadyFinished":"ReadyForService",Job=job,request.Controller,request.Parallelism,
                    Message="Local validation only; AD and WMI were not contacted."});
                return 0;
            }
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
            if(args is ["enterprise-inventory-retry",var sourceId,var retryController,"--silent"]&&Controller(retryController))
            {
                Guid id=Id(sourceId);var store=RemoteBiosInventory.OpenEnterpriseStore();
                var job=await RemoteBiosInventory.RetryEnterpriseAsync(store,id,retryController,cancellation.Token);
                Print(new{Status="Queued",SourceJobId=id,Job=job});return 0;
            }
            if(args is ["enterprise-inventory-status",var statusId,"--silent"])
            {
                Guid id=Id(statusId);var store=RemoteBiosInventory.OpenEnterpriseStore();
                Print(RemoteBiosInventory.RequireEnterpriseJob(store,id));return 0;
            }
            if(args is ["enterprise-inventory-dashboard",var dashboardId,var view,var pageOffset,var pageSize,"--silent"])
            {
                Guid id=Id(dashboardId);
                var group=view.ToLowerInvariant() switch
                {
                    "status"=>EnterpriseDashboardGroup.Status,
                    "models"=>EnterpriseDashboardGroup.Models,
                    "firmware"=>EnterpriseDashboardGroup.Firmware,
                    "diagnostics"=>EnterpriseDashboardGroup.Diagnostics,
                    "changes"=>EnterpriseDashboardGroup.Changes,
                    _=>throw new ArgumentException("Use status, models, firmware, diagnostics or changes.")
                };
                int first=Number(pageOffset,0,EnterpriseInventoryStore.MaxTargets-1);
                int limit=Number(pageSize,1,EnterpriseInventoryStore.MaxResultPage);
                var store=RemoteBiosInventory.OpenSavedInventory();
                var report=store.Dashboard(id,RemoteBiosInventory.EnterpriseOwnerKey(),group,first,limit);
                Print(new{Status="Complete",Dashboard=report});return 0;
            }
            if(args is ["enterprise-inventory-history",var sourceJob,var target,var historyOffset,var historyLimit,"--silent"])
            {
                var store=RemoteBiosInventory.OpenEnterpriseStore();
                var id=Id(sourceJob);
                int first=Number(historyOffset,0,EnterpriseInventoryStore.MaxJobs-1);
                int limit=Number(historyLimit,1,EnterpriseInventoryStore.MaxResultPage);
                var history=store.History(id,target,RemoteBiosInventory.EnterpriseOwnerKey(),first,limit);
                Print(new{Status="Complete",Offset=first,History=history});return 0;
            }
            if((args.Length==5||args.Length==7)&&args[0]=="enterprise-inventory-results"&&args[^1]=="--silent"&&
                (args.Length==5||args[4]=="--filter"))
            {
                string resultId=args[1],offset=args[2],count=args[3];
                EnterpriseInventoryFilter filter=args.Length==5?EnterpriseInventoryFilter.All:args[5].ToLowerInvariant() switch
                {
                    "all"=>EnterpriseInventoryFilter.All,
                    "pending"=>EnterpriseInventoryFilter.Pending,
                    "complete"=>EnterpriseInventoryFilter.Complete,
                    "notlenovo"=>EnterpriseInventoryFilter.NotLenovo,
                    "review"=>EnterpriseInventoryFilter.Review,
                    _=>throw new ArgumentException("Filter must be all, pending, complete, notlenovo or review.")
                };
                Guid id=Id(resultId);int first=Number(offset,0,EnterpriseInventoryStore.MaxTargets-1),
                    limit=Number(count,1,EnterpriseInventoryStore.MaxResultPage);
                var store=RemoteBiosInventory.OpenEnterpriseStore();
                var job=RemoteBiosInventory.RequireEnterpriseJob(store,id);
                var resultRows=store.Rows(id,first,limit,filter);
                if(args.Length==5)Print(new{Job=job,Offset=first,Rows=resultRows});
                else Print(new{Job=job,Offset=first,Filter=filter.ToString(),Matching=job.Count(filter),Rows=resultRows});
                return 0;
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
