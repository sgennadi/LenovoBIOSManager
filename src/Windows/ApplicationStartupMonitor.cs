using System.Diagnostics;
using System.Runtime.InteropServices;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record ApplicationStartupResult(string Status,string Message,int? ProcessId=null,int? ExitCode=null)
{
    public bool Ready=>Status=="Ready";
}

// Startup observation, not a firmware test or proof of application trust.
// The caller has independently verified the entire installation before launch.
public static class ApplicationStartupMonitor
{
    public static Task<ApplicationStartupResult> StartAsync(string executable,string version,CancellationToken token=default)=>
        Task.Run(async()=>{
            if(!ApplicationUpdates.ValidVersion(version)||!Path.IsPathFullyQualified(executable)||
                Path.GetFileName(executable)!="LenovoBIOSManager.exe")
                return new ApplicationStartupResult("LaunchBlocked","Verified GUI executable and version required.");
            token.ThrowIfCancellationRequested();
            try
            {
                using var process=Process.Start(new ProcessStartInfo(executable){
                    UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)!});
                if(process is null)return new("LaunchUncertain","Process handle unavailable. Current version retained.");
                return await ObserveAsync(process,version,TimeSpan.FromSeconds(25),token).ConfigureAwait(false);
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                return new("LaunchUncertain","Startup could not be confirmed ("+ex.GetType().Name+"). Current version retained.");
            }
        },token);

    public static async Task<ApplicationStartupResult> ObserveAsync(Process process,string version,TimeSpan timeout,
        CancellationToken token=default)
    {
        if(!ApplicationUpdates.ValidVersion(version)||timeout<=TimeSpan.Zero||timeout>TimeSpan.FromSeconds(30))
            throw new ArgumentException("Supported version and bounded observation time required.");
        string expected="Lenovo BIOS Manager | "+version;
        int id=process.Id;var elapsed=Stopwatch.StartNew();
        nint stableWindow=0;TimeSpan stableSince=TimeSpan.Zero;
        try
        {
            while(elapsed.Elapsed<timeout)
            {
                token.ThrowIfCancellationRequested();
                process.Refresh();
                if(process.HasExited)return new("Exited","New process exited before readiness. Current version retained.",id,process.ExitCode);
                nint window=process.MainWindowHandle;
                bool ready=window!=0&&GetWindowThreadProcessId(window,out uint owner)!=0&&owner==(uint)id&&
                    IsWindowVisible(window)&&process.MainWindowTitle==expected&&
                    SendMessageTimeout(window,0,0,0,0x23,250,out _)!=0;
                if(ready)
                {
                    if(window!=stableWindow){stableWindow=window;stableSince=elapsed.Elapsed;}
                    else if(elapsed.Elapsed-stableSince>=TimeSpan.FromSeconds(2))
                    {
                        process.Refresh();
                        if(!process.HasExited&&process.MainWindowHandle==window&&process.MainWindowTitle==expected)
                            return new("Ready","Expected main window appeared and responded during startup observation.",id);
                    }
                }
                else stableWindow=0;
                await Task.Delay(150,token).ConfigureAwait(false);
            }
            process.Refresh();
            if(process.HasExited)return new("Exited","New process exited before readiness. Current version retained.",id,process.ExitCode);
            return new("TimedOut","Expected responsive main window was not confirmed. Current version retained. Check the new process before another launch or BIOS operation.",id);
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            return new("LaunchUncertain","Startup observation failed ("+ex.GetType().Name+"). Current version retained; inspect the new process.",id);
        }
    }

    [DllImport("user32.dll",ExactSpelling=true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd,out uint processId);
    [DllImport("user32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",ExactSpelling=true)]
    private static extern nint SendMessageTimeout(nint hwnd,uint msg,nuint wParam,nint lParam,uint flags,uint milliseconds,out nuint result);
}
