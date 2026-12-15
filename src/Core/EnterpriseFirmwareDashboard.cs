using Microsoft.Data.Sqlite;

namespace LenovoBiosManager.Core;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<EnterpriseDashboardGroup>))]
public enum EnterpriseDashboardGroup { Status, Models, Firmware, Diagnostics, Changes }

public sealed record EnterpriseDashboardScope(string Domain,string BaseDn,string Prefix)
{
    public override string ToString()=>Domain+"  |  "+(Prefix.Length==0?"All prefixes":Prefix+"*")+"  |  "+BaseDn;
}

public sealed record EnterpriseDashboardRow(string Label,string Detail,int Devices);

public sealed record EnterpriseDashboardPage(EnterpriseInventoryJob Job,EnterpriseDashboardGroup Group,
    DateTimeOffset SnapshotUtc,string? FirstCheckedUtc,string? LastCheckedUtc,int IncludedDevices,int TotalGroups,
    int Offset,EnterpriseDashboardRow[] Rows);

// This report is intentionally a snapshot of one saved inventory job.
// A retry job is a subset, not a replacement for the original fleet.
public sealed partial class EnterpriseInventoryStore
{
    public EnterpriseDashboardScope[] DashboardScopes(string ownerKey)
    {
        using var db=Open();
        using var cmd=Command(db,"""
            SELECT domain,base_dn,prefix FROM jobs WHERE owner_key=$owner
            GROUP BY domain COLLATE NOCASE,base_dn COLLATE NOCASE,prefix COLLATE NOCASE
            ORDER BY max(created_utc) DESC,domain,base_dn,prefix
            """);
        cmd.Parameters.AddWithValue("$owner",ownerKey.ToUpperInvariant());
        using var reader=cmd.ExecuteReader();
        var scopes=new List<EnterpriseDashboardScope>();
        while(reader.Read())scopes.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2)));
        return scopes.ToArray();
    }

    public EnterpriseDashboardPage Dashboard(Guid jobId,string ownerKey,EnterpriseDashboardGroup group,
        int offset=0,int limit=100)
    {
        if(offset<0||offset>=MaxTargets)throw new ArgumentOutOfRangeException(nameof(offset));
        if(limit is <1 or >MaxResultPage)throw new ArgumentOutOfRangeException(nameof(limit));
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
        string source="targets",prelude="";
        switch(group)
        {
            case EnterpriseDashboardGroup.Status: fields="status,''";where="";break;
            case EnterpriseDashboardGroup.Models: fields=model+",''";where=lenovo;break;
            case EnterpriseDashboardGroup.Firmware: fields=model+","+bios;where=lenovo;break;
            case EnterpriseDashboardGroup.Diagnostics:
                fields="status,CASE WHEN hresult IS NULL THEN '(No HRESULT)' ELSE printf('0x%08X', hresult & 4294967295) END";
                where=" AND status NOT IN ('Pending','Complete','NotLenovo')";break;
            case EnterpriseDashboardGroup.Changes:
                // Only an earlier known version of the same AD object in the same scope is comparable.
                // Resolve the indexed history lookup once per eligible target, even for paged results.
                prelude="""
                    versions AS MATERIALIZED (
                        SELECT cur.job_id,trim(cur.bios) AS current_bios,
                            (SELECT trim(t.bios) FROM targets t JOIN jobs j ON j.id=t.job_id
                             WHERE t.object_guid=cur.object_guid AND t.object_guid IS NOT NULL
                               AND t.checked_utc IS NOT NULL AND t.checked_utc<cur.checked_utc AND t.status<>'Pending'
                               AND t.status IN ('Complete','Partial') AND trim(t.manufacturer) COLLATE NOCASE='LENOVO'
                               AND trim(t.bios) COLLATE NOCASE NOT IN ('','Unknown')
                               AND j.owner_key=$owner AND j.domain=$domain COLLATE NOCASE
                               AND j.base_dn=$scope COLLATE NOCASE AND j.prefix=$prefix COLLATE NOCASE
                             ORDER BY t.checked_utc DESC,t.job_id,t.target LIMIT 1) AS prior_bios
                        FROM targets cur WHERE cur.job_id=$id AND cur.status IN ('Complete','Partial')
                            AND trim(cur.manufacturer) COLLATE NOCASE='LENOVO'
                    ),
                    """;
                source="versions";where="";
                fields="""
                    CASE WHEN current_bios COLLATE NOCASE IN ('','Unknown') THEN 'Unknown BIOS'
                         WHEN prior_bios IS NULL THEN 'No baseline'
                         WHEN current_bios=prior_bios THEN 'Unchanged'
                         ELSE 'Changed' END,''
                    """;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(group));
        }
        string groups="WITH "+prelude+"grouped(label,detail,devices) AS MATERIALIZED (SELECT "+fields+",count(*) FROM "+source+" WHERE job_id=$id"+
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
        int totalGroups=0,included=0;
        var rows=new List<EnterpriseDashboardRow>();
        // A left join retains totals even when the requested page is empty.
        const string order="devices DESC,label COLLATE NOCASE,label,detail COLLATE NOCASE,detail";
        using(var cmd=Query(groups+
            "SELECT totals.*,page.* FROM (SELECT count(*),coalesce(sum(devices),0) FROM grouped) totals "+
            "LEFT JOIN (SELECT label,detail,devices FROM grouped ORDER BY "+order+" LIMIT $limit OFFSET $offset) page ON 1 ORDER BY "+order))
        {
            if(group==EnterpriseDashboardGroup.Changes)
            {
                cmd.Parameters.AddWithValue("$owner",job.OwnerKey);cmd.Parameters.AddWithValue("$domain",job.Domain);
                cmd.Parameters.AddWithValue("$scope",job.BaseDn);cmd.Parameters.AddWithValue("$prefix",job.Prefix);
            }
            cmd.Parameters.AddWithValue("$limit",limit);cmd.Parameters.AddWithValue("$offset",offset);
            using var r=cmd.ExecuteReader();
            while(r.Read())
            {
                totalGroups=r.GetInt32(0);included=r.GetInt32(1);
                if(!r.IsDBNull(2))rows.Add(new(r.GetString(2),r.GetString(3),r.GetInt32(4)));
            }
        }
        tx.Commit();
        return new(job,group,DateTimeOffset.UtcNow,first,last,included,totalGroups,offset,rows.ToArray());
    }
}
