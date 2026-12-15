using Microsoft.Data.Sqlite;

namespace LenovoBiosManager.Core;

public enum EnterpriseDashboardGroup { Status, Models, Firmware, Diagnostics }

public sealed record EnterpriseDashboardRow(string Label,string Detail,int Devices);

public sealed record EnterpriseDashboardPage(EnterpriseInventoryJob Job,EnterpriseDashboardGroup Group,
    DateTimeOffset SnapshotUtc,string? FirstCheckedUtc,string? LastCheckedUtc,int IncludedDevices,int TotalGroups,
    int Offset,EnterpriseDashboardRow[] Rows);

// This report is intentionally a snapshot of one saved inventory job.
// A retry job is a subset, not a replacement for the original fleet.
public sealed partial class EnterpriseInventoryStore
{
    public EnterpriseDashboardPage Dashboard(Guid jobId,string ownerKey,EnterpriseDashboardGroup group,
        int offset=0,int limit=100)
    {
        if(offset<0||offset>=MaxTargets||limit is <1 or >MaxResultPage)
            throw new ArgumentOutOfRangeException(nameof(offset));
        using var db=Open();
        using var tx=db.BeginTransaction(deferred:true);
        EnterpriseInventoryJob job;
        using(var cmd=Command(db,JobQuery+" WHERE j.id=$id AND j.owner_key=$owner",tx))
        {
            cmd.Parameters.AddWithValue("$id",Key(jobId));cmd.Parameters.AddWithValue("$owner",ownerKey.ToUpperInvariant());
            using var r=cmd.ExecuteReader();
            if(!r.Read())throw new UnauthorizedAccessException("Inventory job is not accessible to the current operator.");
            job=ReadJob(r);
        }
        // Missing models and firmware versions remain explicit groups.
        // Include partial Lenovo reads but never classify an unknown maker as Lenovo.
        const string model="CASE WHEN trim(model)='' OR trim(model) COLLATE NOCASE='Unknown' THEN '(Unknown model)' ELSE trim(model) END";
        const string bios="CASE WHEN trim(bios)='' OR trim(bios) COLLATE NOCASE='Unknown' THEN '(Unknown BIOS)' ELSE trim(bios) END";
        const string lenovo=" AND trim(manufacturer) COLLATE NOCASE='LENOVO' AND status IN ('Complete','Partial')";
        string fields,where;
        switch(group)
        {
            case EnterpriseDashboardGroup.Status: fields="status,''";where="";break;
            case EnterpriseDashboardGroup.Models: fields=model+",''";where=lenovo;break;
            case EnterpriseDashboardGroup.Firmware: fields=model+","+bios;where=lenovo;break;
            case EnterpriseDashboardGroup.Diagnostics:
                fields="status,CASE WHEN hresult IS NULL THEN '(No HRESULT)' ELSE printf('0x%08X', hresult & 4294967295) END";
                where=" AND status NOT IN ('Pending','Complete','NotLenovo')";break;
            default: throw new ArgumentOutOfRangeException(nameof(group));
        }
        string groups="WITH grouped(label,detail,devices) AS (SELECT "+fields+",count(*) FROM targets WHERE job_id=$id"+
            where+" GROUP BY 1,2) ";
        SqliteCommand Query(string sql)
        {
            var command=Command(db,sql,tx);
            command.Parameters.AddWithValue("$id",Key(jobId));return command;
        }
        string? first=null,last=null;
        using(var cmd=Query("SELECT min(checked_utc),max(checked_utc) FROM targets WHERE job_id=$id"))
        using(var r=cmd.ExecuteReader())
        {
            if(r.Read()){first=r.IsDBNull(0)?null:r.GetString(0);last=r.IsDBNull(1)?null:r.GetString(1);}
        }
        int totalGroups,included;
        using(var cmd=Query(groups+"SELECT count(*),coalesce(sum(devices),0) FROM grouped"))
        using(var r=cmd.ExecuteReader())
        {
            if(!r.Read())throw new InvalidDataException("Dashboard summary unavailable.");
            totalGroups=r.GetInt32(0);included=r.GetInt32(1);
        }
        var rows=new List<EnterpriseDashboardRow>();
        using(var cmd=Query(groups+"SELECT label,detail,devices FROM grouped ORDER BY devices DESC,label COLLATE NOCASE,label,detail COLLATE NOCASE,detail LIMIT $limit OFFSET $offset"))
        {
            cmd.Parameters.AddWithValue("$limit",limit);cmd.Parameters.AddWithValue("$offset",offset);
            using var r=cmd.ExecuteReader();
            while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2)));
        }
        tx.Commit();
        return new(job,group,DateTimeOffset.UtcNow,first,last,included,totalGroups,offset,rows.ToArray());
    }
}
