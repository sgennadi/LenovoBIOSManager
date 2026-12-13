using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace LenovoBiosManager.WinPE
{
    internal static partial class Program
    {
        // Resolve AFTER argument parsing, never against the caller's working
        // directory. Like the standalone Provisioning 0.1.6 correction, a
        // missing primary application root has an explicit path fallback.
        internal static string AuditDirectory(string requested,string applicationRoot,string assemblyPath)
        {
            if(requested!=null)
            {
                if(string.IsNullOrWhiteSpace(requested))
                    throw new ArgumentException("Explicit log directory is empty.");
                return AbsoluteLocalPath(requested);
            }
            string root=applicationRoot;
            if(string.IsNullOrWhiteSpace(root))
            {
                if(string.IsNullOrWhiteSpace(assemblyPath))
                    throw new ArgumentException("Cannot determine WinPE application directory.");
                root=Path.GetDirectoryName(AbsoluteLocalPath(assemblyPath));
            }
            return AbsoluteLocalPath(Path.Combine(AbsoluteLocalPath(root),"Logs"));
        }

        private static string AbsoluteLocalPath(string value)
        {
            if(string.IsNullOrWhiteSpace(value)||value.Length<3||value.Length>220||
                !((value[0]>='A'&&value[0]<='Z')||(value[0]>='a'&&value[0]<='z'))||
                value[1]!=':'||value[2]!='\\'||value.IndexOf(':',2)>=0||
                value.IndexOfAny(new[]{'\r','\n','\0','"','*','?','|','<','>'})>=0)
                throw new ArgumentException("Absolute local drive path required.");
            string path=Path.GetFullPath(value);
            if(path.Length>220)throw new ArgumentException("Log path too long.");
            return path;
        }

        internal static string WriteAudit(string directory,Func<TextWriter,int> observe,out int exitCode)
        {
            directory=AbsoluteLocalPath(directory);
            Directory.CreateDirectory(directory);
            // Do not overwrite or append to an existing audit. No credentials
            // or write operations are accepted by this read-only command.
            string file=Path.Combine(directory,"BIOS-Audit-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+
                Guid.NewGuid().ToString("N")+".json");
            using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
            using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))
            {
                exitCode=observe(writer);
                writer.Flush();stream.Flush(true);
            }
            return file;
        }

        private static int Audit(string requested)
        {
            try
            {
                string directory=AuditDirectory(requested,AppDomain.CurrentDomain.BaseDirectory,
                    Assembly.GetExecutingAssembly().Location);
                int exitCode;
                string file=WriteAudit(directory,writer=>Scan("scan",writer),out exitCode);
                // Preserve the JSON/exit contract; the path is informational.
                Console.Write(File.ReadAllText(file));
                Console.Error.WriteLine("Audit log: "+file);
                return exitCode;
            }
            catch(Exception ex)
            {
                Console.WriteLine(Json(new[]{Pair("Status","AuditUnavailable"),Pair("Error",ex.GetType().Name)}));
                return 2;
            }
        }

        private static void AuditSelfTest(Action<bool> check)
        {
            check(AuditDirectory(null,@"X:\LenovoBIOSManager",@"X:\Other\LenovoBIOSManager.WinPE.exe")==
                @"X:\LenovoBIOSManager\Logs");
            check(AuditDirectory(null,"",@"X:\LenovoBIOSManager\LenovoBIOSManager.WinPE.exe")==
                @"X:\LenovoBIOSManager\Logs");
            check(AuditDirectory(@"X:\BIOS\Logs",null,null)==@"X:\BIOS\Logs");
            foreach(string invalid in new[]{"","Logs",@"X:Logs",@"\\host\share\Logs",@"X:\Logs:stream"})
            {
                bool rejected=false;
                try{AuditDirectory(invalid,@"X:\LenovoBIOSManager",null);}
                catch(ArgumentException){rejected=true;}
                check(rejected);
            }
            string dir=Path.Combine(Path.GetTempPath(),"LBM-Audit-"+Guid.NewGuid().ToString("N"));
            try
            {
                string file=WriteAudit(dir,w=>{w.WriteLine("{\"Status\":\"Fixture\"}");return 2;},out int code);
                string second=WriteAudit(dir,w=>{w.WriteLine("{\"Status\":\"Second\"}");return 0;},out int success);
                check(code==2&&success==0&&file!=second&&File.ReadAllText(file).Trim()=="{\"Status\":\"Fixture\"}"&&
                    File.ReadAllText(second).Trim()=="{\"Status\":\"Second\"}");
            }
            finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
        }
    }
}
