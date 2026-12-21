using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

// Explicit one-job SCM host. No installer, service recovery, scheduling,
// password storage, arbitrary queue discovery or firmware write entry point.
internal static class EnterpriseInventoryService
{
    internal const string Name="LenovoBIOSInventory";

    internal static EnterpriseInventoryJob Check(EnterpriseInventoryWorkerRequest request)
    {
        request.Validate();
        var store=RemoteBiosInventory.OpenExistingServiceInventory(true);
        return EnterpriseInventoryWorker.Check(store,request,RemoteBiosInventory.EnterpriseOwnerKey());
    }

    internal static async Task<int> HostAsync(EnterpriseInventoryWorkerRequest request)
    {
        request.Validate();
        if(!WindowsServiceHelpers.IsWindowsService())
            throw new InvalidOperationException("This command must be launched by Windows Service Control Manager. Use service-check for local validation.");

        // No external appsettings, environment-based job selection or implicit
        // credentials. The immutable request comes exclusively from the explicitly
        // configured service command line.
        var builder=new HostApplicationBuilder(new HostApplicationBuilderSettings{
            DisableDefaults=true,Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Services.AddWindowsService(options=>options.ServiceName=Name);
        builder.Services.Configure<HostOptions>(options=>options.ShutdownTimeout=TimeSpan.FromMinutes(2));
        builder.Logging.AddFilter<EventLogLoggerProvider>(level=>level>=LogLevel.Information);
        var outcome=new Outcome();
        builder.Services.AddHostedService<Worker>(services=>new Worker(request,outcome,
            services.GetRequiredService<IHostApplicationLifetime>(),services.GetRequiredService<ILogger<Worker>>()));
        using var host=builder.Build();
        await host.RunAsync().ConfigureAwait(false);
        return outcome.ExitCode;
    }

    private sealed class Outcome
    {
        internal int ExitCode=2;
    }

    private sealed class Worker(EnterpriseInventoryWorkerRequest request,Outcome outcome,
        IHostApplicationLifetime lifetime,ILogger<Worker> log):BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                stoppingToken.ThrowIfCancellationRequested();
                var store=RemoteBiosInventory.OpenExistingServiceInventory(false);
                string owner=RemoteBiosInventory.EnterpriseOwnerKey();
                var result=await EnterpriseInventoryWorker.RunOnceAsync(store,request,owner,
                    (id,dc,parallel,token)=>RemoteBiosInventory.RunEnterpriseAsync(store,id,dc,parallel,null,token),
                    stoppingToken).ConfigureAwait(false);
                outcome.ExitCode=stoppingToken.IsCancellationRequested?130:
                    result.Job.Pending>0||result.Job.Other>0?3:0;
                log.LogInformation("Inventory job {JobId} stopped. Processed {Processed} of {Total}; pending {Pending}; review {Other}. {Reason}",
                    result.Job.Id,result.Job.Processed,result.Job.Total,result.Job.Pending,result.Job.Other,result.Reason);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested)
            {
                outcome.ExitCode=130;
                log.LogInformation("Inventory job {JobId} paused; completed checkpoints retained.",request.JobId);
            }
            catch(Exception ex)
            {
                outcome.ExitCode=2;
                // Do not write domain names, passwords or WMI exception details
                // into the machine-wide Application log.
                log.LogWarning("Inventory job {JobId} blocked ({ErrorType}); no automatic retry.",request.JobId,ex.GetType().Name);
            }
            finally
            {
                // Stop cleanly instead of retrying an authentication rejection,
                // a partial roster, or an unavailable DB.
                lifetime.StopApplication();
            }
        }
    }
}
