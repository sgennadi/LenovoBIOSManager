using System.Text.Json;

namespace LenovoBiosManager.Core;

// Report export must never replace an existing report or publish partial JSON.
// Stage and flush in the selected destination directory, then rename without
// overwrite. A failure removes only the staging file created by this call.
public static class JsonReportExport
{
    public static void WriteNew(string path,object report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string destination=Path.GetFullPath(path);
        string parent=Path.GetDirectoryName(destination)??throw new ArgumentException("Report directory required.",nameof(path));
        if(File.Exists(destination))throw new IOException("Report already exists; select a new filename.");
        string staging=Path.Combine(parent,".lenovo-report-"+Guid.NewGuid().ToString("N")+".tmp");
        bool created=false;
        try
        {
            using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                JsonSerializer.Serialize(output,report,Codec.Json);
                output.Flush(true);
            }
            File.Move(staging,destination,false);
            created=false;
        }
        finally
        {
            if(created)File.Delete(staging);
        }
    }
}
