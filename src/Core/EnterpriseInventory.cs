using Microsoft.Data.Sqlite;

namespace LenovoBiosManager.Core;

public sealed record EnterpriseInventoryJob(Guid Id,string Domain,string BaseDn,string Prefix,string OwnerKey,
    DateTimeOffset CreatedUtc,int Total,int Pending,int Complete,int NotLenovo,int Other)
{
    public int Processed=>Total-Pending;
    public string State=>Pending==0?"Finished":"Pending";
    public int Count(EnterpriseInventoryFilter filter)=>filter switch
    {
        EnterpriseInventoryFilter.All=>Total,
        EnterpriseInventoryFilter.Pending=>Pending,
        EnterpriseInventoryFilter.Complete=>Complete,
        EnterpriseInventoryFilter.NotLenovo=>NotLenovo,
        EnterpriseInventoryFilter.Review=>Other,
        _=>throw new ArgumentOutOfRangeException(nameof(filter))
    };
}

public sealed record EnterpriseInventoryRow(string Target,string Status,string Manufacturer,string Model,string Bios,
    int Settings,int? HResult,string? CheckedUtc,Guid? ObjectGuid);

public sealed record EnterpriseBiosObservation(Guid JobId,string Target,Guid ObjectGuid,string Status,
    string Manufacturer,string Model,string Bios,int Settings,int? HResult,string CheckedUtc);

public sealed record EnterpriseBiosHistory(Guid ObjectGuid,int Total,EnterpriseBiosObservation[] Observations);

public sealed record EnterpriseInventoryProgress(EnterpriseInventoryJob Job,string Reason);

// Counts, rows and retry eligibility from the same authorized read snapshot.
public sealed record EnterpriseInventoryPage(EnterpriseInventoryJob Job,int Offset,
    EnterpriseInventoryRow[] Rows,bool CanRetry);

public enum EnterpriseInventoryFilter { All, Pending, Complete, NotLenovo, Review }

// Read-only inventory queue. The unit of durable completion is one transaction
// of at most 200 observations, not a fleet-wide firmware operation.
public sealed partial class EnterpriseInventoryStore
{
    public const int MaxJobs=1000,MaxTargets=100000,MaxResultPage=500;
    private readonly string path;
    private readonly string connectionString;

    private readonly bool readOnly;
    public static EnterpriseInventoryStore OpenReadOnly(string databasePath)=>new(databasePath,true);
    public static EnterpriseInventoryStore OpenExistingWritable(string databasePath)=>new(databasePath,false,true);
    public EnterpriseInventoryStore(string databasePath):this(databasePath,false){}
    private EnterpriseInventoryStore(string databasePath,bool readOnly,bool existingOnly=false)
    {
        this.readOnly=readOnly;
        path=Path.GetFullPath(databasePath);
        string parent=Path.GetDirectoryName(path)??throw new ArgumentException("Database directory required.");
        if(!Directory.Exists(parent))throw new DirectoryNotFoundException(parent);
        RequirePlain(parent);
        foreach(string file in new[]{path,path+"-wal",path+"-shm",path+".writer"})
            if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Redirected queue file.");
        connectionString=new SqliteConnectionStringBuilder{DataSource=path,Mode=readOnly?SqliteOpenMode.ReadOnly:existingOnly?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadWriteCreate,Pooling=false,DefaultTimeout=15}.ToString();
        using var db=Open();
        long Schema()
        {
            using var version=Command(db,"PRAGMA user_version");
            return Convert.ToInt64(version.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture);
        }
        if(Schema()==4)return;
        if(readOnly)throw new InvalidDataException("Saved reports require schema v4. Back up the database before upgrading through Inventory jobs.");
        if(existingOnly)throw new InvalidDataException("Existing schema v4 inventory required; the worker cannot migrate a database.");
        using var gate=Writer();
        long schema=Schema();
        if(schema==4)return;
        if(schema==1)
        {
            // Preserve old observations. Old pending targets have no stable AD
            // identity and will require a new job, not a blind read on resume.
            using var migration=db.BeginTransaction();
            using var alter=Command(db,"ALTER TABLE targets ADD COLUMN object_guid TEXT; PRAGMA user_version=2;",migration);
            alter.ExecuteNonQuery();migration.Commit();schema=2;
        }
        if(schema==0)
        {
        using var wal=Command(db,"PRAGMA journal_mode=WAL");
        if(!string.Equals(Convert.ToString(wal.ExecuteScalar()),"wal",StringComparison.OrdinalIgnoreCase))
            throw new IOException("SQLite WAL unavailable.");
        using var tx=db.BeginTransaction();
        using var create=Command(db,"""
            CREATE TABLE jobs(id TEXT PRIMARY KEY, domain TEXT NOT NULL, base_dn TEXT NOT NULL,
                prefix TEXT NOT NULL, owner_key TEXT NOT NULL, created_utc TEXT NOT NULL);
            CREATE TABLE targets(job_id TEXT NOT NULL REFERENCES jobs(id), target TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'Pending', manufacturer TEXT NOT NULL DEFAULT '',
                model TEXT NOT NULL DEFAULT '', bios TEXT NOT NULL DEFAULT '',
                settings INTEGER NOT NULL DEFAULT 0, hresult INTEGER, checked_utc TEXT,object_guid TEXT NOT NULL,
                PRIMARY KEY(job_id,target));
            CREATE INDEX pending_targets ON targets(job_id,status,target);
            PRAGMA user_version=2;
            """,tx);
        create.ExecuteNonQuery();tx.Commit();schema=2;
        }
        if(schema==2)
        {
        // Backfill once; keep counts in the same transaction as target changes.
        using var counters=db.BeginTransaction();
        using var upgrade=Command(db,"""
            CREATE TABLE job_counts(job_id TEXT PRIMARY KEY REFERENCES jobs(id) ON DELETE CASCADE,
                total INTEGER NOT NULL DEFAULT 0 CHECK(total>=0),
                pending INTEGER NOT NULL DEFAULT 0 CHECK(pending>=0),
                complete INTEGER NOT NULL DEFAULT 0 CHECK(complete>=0),
                not_lenovo INTEGER NOT NULL DEFAULT 0 CHECK(not_lenovo>=0),
                other INTEGER NOT NULL DEFAULT 0 CHECK(other>=0),
                CHECK(total=pending+complete+not_lenovo+other));
            INSERT INTO job_counts
                SELECT j.id,count(t.target),
                    sum(CASE WHEN t.status='Pending' THEN 1 ELSE 0 END),
                    sum(CASE WHEN t.status='Complete' THEN 1 ELSE 0 END),
                    sum(CASE WHEN t.status='NotLenovo' THEN 1 ELSE 0 END),
                    sum(CASE WHEN t.status NOT IN ('Pending','Complete','NotLenovo') THEN 1 ELSE 0 END)
                FROM jobs j LEFT JOIN targets t ON j.id=t.job_id GROUP BY j.id;
            CREATE TRIGGER job_counts_insert AFTER INSERT ON jobs BEGIN
                INSERT INTO job_counts(job_id) VALUES(NEW.id);
            END;
            CREATE TRIGGER target_counts_insert AFTER INSERT ON targets BEGIN
                UPDATE job_counts SET total=total+1,
                    pending=pending+(NEW.status='Pending'),
                    complete=complete+(NEW.status='Complete'),
                    not_lenovo=not_lenovo+(NEW.status='NotLenovo'),
                    other=other+(NEW.status NOT IN ('Pending','Complete','NotLenovo'))
                WHERE job_id=NEW.job_id;
            END;
            CREATE TRIGGER target_counts_update AFTER UPDATE OF status ON targets
                WHEN OLD.status<>NEW.status BEGIN
                UPDATE job_counts SET
                    pending=pending+(NEW.status='Pending')-(OLD.status='Pending'),
                    complete=complete+(NEW.status='Complete')-(OLD.status='Complete'),
                    not_lenovo=not_lenovo+(NEW.status='NotLenovo')-(OLD.status='NotLenovo'),
                    other=other+(NEW.status NOT IN ('Pending','Complete','NotLenovo'))-
                        (OLD.status NOT IN ('Pending','Complete','NotLenovo'))
                WHERE job_id=NEW.job_id;
            END;
            CREATE TRIGGER target_counts_delete AFTER DELETE ON targets BEGIN
                UPDATE job_counts SET total=total-1,
                    pending=pending-(OLD.status='Pending'),
                    complete=complete-(OLD.status='Complete'),
                    not_lenovo=not_lenovo-(OLD.status='NotLenovo'),
                    other=other-(OLD.status NOT IN ('Pending','Complete','NotLenovo'))
                WHERE job_id=OLD.job_id;
            END;
            CREATE INDEX jobs_scope ON jobs(owner_key,domain COLLATE NOCASE,base_dn COLLATE NOCASE,prefix COLLATE NOCASE,created_utc DESC);
            CREATE INDEX review_targets ON targets(job_id,target)
                WHERE status NOT IN ('Pending','Complete','NotLenovo');
            PRAGMA user_version=3;
            """,counters);
        upgrade.ExecuteNonQuery();counters.Commit();schema=3;
        }
        if(schema!=3)throw new InvalidDataException("Unknown enterprise queue schema.");
        using var history=db.BeginTransaction();
        using var historyIndex=Command(db,"""
            CREATE INDEX bios_history_guid ON targets(object_guid,checked_utc DESC,job_id,target)
                WHERE object_guid IS NOT NULL AND checked_utc IS NOT NULL AND status<>'Pending';
            PRAGMA user_version=4;
            """,history);
        historyIndex.ExecuteNonQuery();history.Commit();
    }

    private static void RequirePlain(string directory)
    {
        for(var d=new DirectoryInfo(directory);d is not null;d=d.Parent)
            if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Queue path must be an existing non-redirected directory.");
    }

    private FileStream Writer()=>readOnly?throw new InvalidOperationException("This inventory is read-only."):new(path+".writer",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);

    private SqliteConnection Open()
    {
        var db=new SqliteConnection(connectionString);
        try
        {
            db.Open();
            using var cmd=Command(db,"PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL; PRAGMA busy_timeout=15000;");
            cmd.ExecuteNonQuery();return db;
        }
        catch{db.Dispose();throw;}
    }
    private static SqliteCommand Command(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {
        var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.Transaction=tx;return cmd;
    }
    private static string Key(Guid id)=>id.ToString("N");
    private static string Stamp(DateTimeOffset time)=>time.ToUniversalTime().ToString("O",System.Globalization.CultureInfo.InvariantCulture);
    private static string Text(string? value,int max=512)
    {
        string s=new((value??"").Where(c=>!char.IsControl(c)).Take(max).ToArray());
        return s;
    }

    public static HashSet<string> AuthorizedTargets(DirectoryInventoryReport roster)=>
        AuthorizedIdentities(roster).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string,Guid> AuthorizedIdentities(DirectoryInventoryReport roster)
    {
        if(roster.Status!="Complete"||!DirectoryInventoryPolicy.ValidFqdn(roster.Domain)||
            roster.BaseDn is not {Length:>0 and <=2048}||roster.BaseDn.Any(char.IsControl)||
            roster.Computers is not {Length:<=MaxTargets})
            throw new InvalidDataException("Complete authenticated AD roster required; partial lists cannot create or resume fleet jobs.");
        var rows=roster.Computers;
        var eligible=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);
        var ambiguous=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds=new HashSet<Guid>();
        var ambiguousIds=new HashSet<Guid>();
        foreach(var row in rows)
        {
            if(DirectoryInventoryPolicy.ValidFqdn(row.DnsHostName)&&!seen.Add(row.DnsHostName))
                ambiguous.Add(row.DnsHostName);
            if(row.ObjectGuid is Guid id&&id!=Guid.Empty)
            {
                if(!seenIds.Add(id))ambiguousIds.Add(id);
                if(DirectoryAccess.Eligible(row,roster.Domain!)&&
                    DirectoryInventoryPolicy.ValidSearchBase(row.DistinguishedName,roster.BaseDn!))
                    eligible.TryAdd(row.DnsHostName.ToLowerInvariant(),id);
            }
        }
        foreach(var key in eligible.Where(kv=>ambiguous.Contains(kv.Key)||ambiguousIds.Contains(kv.Value)).Select(kv=>kv.Key).ToArray())
            eligible.Remove(key);
        return eligible;
    }

    public EnterpriseInventoryJob Create(DirectoryInventoryReport roster,string prefix,string ownerKey,IEnumerable<string> requested)
    {
        var allowed=AuthorizedIdentities(roster);
        if(!WimReadiness.IsSha256(ownerKey)||prefix.Length!=0&&!DirectoryInventoryPolicy.ValidPrefix(prefix))
            throw new ArgumentException("Exact account identity and directory scope required.");
        var input=requested.Take(MaxTargets+1).ToArray();
        if(input.Length is <1 or >MaxTargets||input.Any(t=>!allowed.ContainsKey(t))||
            input.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=input.Length)
            throw new ArgumentException("Select unique eligible computer FQDNs from the complete AD roster.");
        var id=Guid.NewGuid();var now=DateTimeOffset.UtcNow;
        using var gate=Writer();using var db=Open();
        using var count=Command(db,"SELECT count(*) FROM jobs");
        if(Convert.ToInt64(count.ExecuteScalar())>=MaxJobs)throw new InvalidOperationException("Queue job limit reached.");
        using var tx=db.BeginTransaction();
        using(var insert=Command(db,"INSERT INTO jobs VALUES($id,$domain,$scope,$prefix,$owner,$utc)",tx))
        {
            insert.Parameters.AddWithValue("$id",Key(id));insert.Parameters.AddWithValue("$domain",roster.Domain!.ToLowerInvariant());
            insert.Parameters.AddWithValue("$scope",roster.BaseDn!);insert.Parameters.AddWithValue("$prefix",prefix);
            insert.Parameters.AddWithValue("$owner",ownerKey.ToUpperInvariant());insert.Parameters.AddWithValue("$utc",Stamp(now));
            insert.ExecuteNonQuery();
        }
        using(var insert=Command(db,"INSERT INTO targets(job_id,target,object_guid) VALUES($id,$target,$guid)",tx))
        {
            insert.Parameters.AddWithValue("$id",Key(id));var target=insert.Parameters.Add("$target",SqliteType.Text);
            var objectGuid=insert.Parameters.Add("$guid",SqliteType.Text);insert.Prepare();
            foreach(var name in input){target.Value=name.ToLowerInvariant();objectGuid.Value=Key(allowed[name]);insert.ExecuteNonQuery();}
        }
        tx.Commit();
        return Get(db,id);
    }

    // Retry is an explicitly created independent read-only job. The original
    // observations remain intact and only still-bound AD objects can enter it.
    public EnterpriseInventoryJob CreateRetry(Guid sourceId,DirectoryInventoryReport current,string ownerKey)
    {
        var allowed=AuthorizedIdentities(current);
        var source=Get(sourceId);
        if(!source.OwnerKey.Equals(ownerKey,StringComparison.OrdinalIgnoreCase)||
            !source.Domain.Equals(current.Domain,StringComparison.OrdinalIgnoreCase)||
            !source.BaseDn.Equals(current.BaseDn,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Original operator and authenticated AD scope required.");
        if(source.Pending!=0)throw new InvalidOperationException("Finish or resume the original job before retrying results.");
        var targets=new List<string>();
        using(var db=Open())
        {
            foreach(var (target,previous) in RetryCandidates(db,sourceId))
                if(allowed.TryGetValue(target,out Guid currentId)&&previous==currentId)
                    targets.Add(target);
        }
        if(targets.Count==0)throw new InvalidOperationException("No retryable observations remain in the original AD scope.");
        return Create(current,source.Prefix,ownerKey,targets);
    }

    // Do not retry authorization/account failures or known identity problems.
    // Unknown transport failures are still eligible for an explicit new job.
    private static bool RetryDenied(int? hr)=>AuthenticationFailure(hr)||hr is int value&&unchecked((uint)value) is
        0x80070005 or 0x80041003 or 0x80041062;

    private static IEnumerable<(string Target,Guid ObjectGuid)> RetryCandidates(SqliteConnection db,Guid id,SqliteTransaction? tx=null)
    {
        using var cmd=Command(db,"SELECT target,object_guid,hresult FROM targets WHERE job_id=$id AND status IN ('Unavailable','Partial') ORDER BY target",tx);
        cmd.Parameters.AddWithValue("$id",Key(id));
        using var r=cmd.ExecuteReader();
        while(r.Read())
            if(!r.IsDBNull(1)&&!RetryDenied(r.IsDBNull(2)?null:r.GetInt32(2))&&
                Guid.TryParseExact(r.GetString(1),"N",out Guid previous)&&previous!=Guid.Empty)
                yield return (r.GetString(0),previous);
    }

    public bool HasRetryCandidates(Guid sourceId,string ownerKey)
    {
        using var db=Open();var source=Get(db,sourceId);
        if(!source.OwnerKey.Equals(ownerKey,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Original operator required.");
        return source.Pending==0&&source.Other>0&&RetryCandidates(db,sourceId).Any();
    }

    private static EnterpriseInventoryJob ReadJob(SqliteDataReader r)=>new(Guid.ParseExact(r.GetString(0),"N"),
        r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),
        DateTimeOffset.Parse(r.GetString(5),System.Globalization.CultureInfo.InvariantCulture),
        r.GetInt32(6),r.GetInt32(7),r.GetInt32(8),r.GetInt32(9),r.GetInt32(10));
    private const string JobQuery="""
        SELECT j.id,j.domain,j.base_dn,j.prefix,j.owner_key,j.created_utc,c.total,
            c.pending,c.complete,c.not_lenovo,c.other
        FROM jobs j JOIN job_counts c ON j.id=c.job_id
        """;
    private static EnterpriseInventoryJob Get(SqliteConnection db,Guid id,SqliteTransaction? tx=null)
    {
        using var cmd=Command(db,JobQuery+" WHERE j.id=$id",tx);
        cmd.Parameters.AddWithValue("$id",Key(id));using var r=cmd.ExecuteReader();
        if(!r.Read())throw new InvalidDataException("Inventory job missing.");
        return ReadJob(r);
    }
    public EnterpriseInventoryJob Get(Guid id){using var db=Open();return Get(db,id);}
    public EnterpriseInventoryJob[] List(string ownerKey,string domain,string baseDn,string prefix)
    {
        using var db=Open();
        using var cmd=Command(db,JobQuery+" WHERE j.owner_key=$owner AND j.domain=$domain COLLATE NOCASE AND j.base_dn=$scope COLLATE NOCASE AND j.prefix=$prefix COLLATE NOCASE ORDER BY j.created_utc DESC LIMIT 1000");
        cmd.Parameters.AddWithValue("$owner",ownerKey.ToUpperInvariant());cmd.Parameters.AddWithValue("$domain",domain);
        cmd.Parameters.AddWithValue("$scope",baseDn);cmd.Parameters.AddWithValue("$prefix",prefix);
        using var r=cmd.ExecuteReader();var rows=new List<EnterpriseInventoryJob>();
        while(r.Read())rows.Add(ReadJob(r));return rows.ToArray();
    }
    public EnterpriseInventoryRow[] Rows(Guid id,int offset=0,int limit=100,EnterpriseInventoryFilter filter=EnterpriseInventoryFilter.All)
    {
        if(offset<0||offset>=MaxTargets||limit is <1 or >MaxResultPage)throw new ArgumentOutOfRangeException(nameof(offset));
        using var db=Open();
        return ReadRows(db,id,offset,limit,filter);
    }

    public EnterpriseInventoryPage ReadPage(Guid id,string ownerKey,string domain,string baseDn,string prefix,
        int requestedOffset=0,int limit=100,EnterpriseInventoryFilter filter=EnterpriseInventoryFilter.All)
    {
        if(requestedOffset<0||requestedOffset>=MaxTargets||limit is <1 or >MaxResultPage)
            throw new ArgumentOutOfRangeException(nameof(requestedOffset));
        using var db=Open();
        using var tx=db.BeginTransaction(deferred:true);
        var job=Get(db,id,tx);
        if(!job.OwnerKey.Equals(ownerKey,StringComparison.OrdinalIgnoreCase)||
            !job.Domain.Equals(domain,StringComparison.OrdinalIgnoreCase)||
            !job.BaseDn.Equals(baseDn,StringComparison.OrdinalIgnoreCase)||
            !job.Prefix.Equals(prefix,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Original operator and AD scope required.");
        int count=job.Count(filter);
        int offset=requestedOffset>=count?Math.Max(0,(count-1)/limit*limit):requestedOffset;
        var rows=count==0?Array.Empty<EnterpriseInventoryRow>():ReadRows(db,id,offset,limit,filter,tx);
        bool canRetry=job.Pending==0&&job.Other>0&&RetryCandidates(db,id,tx).Any();
        tx.Commit();
        return new(job,offset,rows,canRetry);
    }

    private static EnterpriseInventoryRow[] ReadRows(SqliteConnection db,Guid id,int offset,int limit,
        EnterpriseInventoryFilter filter,SqliteTransaction? tx=null)
    {
        string predicate=filter switch
        {
            EnterpriseInventoryFilter.All=>"",
            EnterpriseInventoryFilter.Pending=>" AND status='Pending'",
            EnterpriseInventoryFilter.Complete=>" AND status='Complete'",
            EnterpriseInventoryFilter.NotLenovo=>" AND status='NotLenovo'",
            EnterpriseInventoryFilter.Review=>" AND status NOT IN ('Pending','Complete','NotLenovo')",
            _=>throw new ArgumentOutOfRangeException(nameof(filter))
        };
        using var cmd=Command(db,"SELECT target,status,manufacturer,model,bios,settings,hresult,checked_utc,object_guid FROM targets WHERE job_id=$id"+predicate+" ORDER BY target LIMIT $limit OFFSET $offset",tx);
        cmd.Parameters.AddWithValue("$id",Key(id));cmd.Parameters.AddWithValue("$limit",limit);cmd.Parameters.AddWithValue("$offset",offset);
        using var r=cmd.ExecuteReader();var rows=new List<EnterpriseInventoryRow>();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetInt32(5),
            r.IsDBNull(6)?null:r.GetInt32(6),r.IsDBNull(7)?null:r.GetString(7),
            r.IsDBNull(8)?null:Guid.ParseExact(r.GetString(8),"N")));
        return rows.ToArray();
    }
    // Identity is anchored in a row of an authorized job, not a supplied
    // hostname alone. The exact operator/domain/OU/prefix is retained.
    // Reports describe observations, never assert a firmware update occurred.
    public EnterpriseBiosHistory History(Guid sourceId,string sourceTarget,string ownerKey,int offset=0,int limit=100)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(sourceTarget)||offset<0||offset>=MaxJobs||
            limit is <1 or >MaxResultPage)throw new ArgumentException("Valid source target and history page required.");
        using var db=Open();
        // One read snapshot keeps count and page consistent during other jobs.
        using var tx=db.BeginTransaction(deferred:true);
        string objectKey,domain,scope,prefix;
        using(var source=Command(db,"""
            SELECT t.object_guid,j.domain,j.base_dn,j.prefix
            FROM jobs j JOIN targets t ON t.job_id=j.id
            WHERE j.id=$job AND j.owner_key=$owner AND t.target=$target
            """,tx))
        {
            source.Parameters.AddWithValue("$job",Key(sourceId));
            source.Parameters.AddWithValue("$owner",ownerKey.ToUpperInvariant());
            source.Parameters.AddWithValue("$target",sourceTarget.ToLowerInvariant());
            using var r=source.ExecuteReader();
            if(!r.Read())throw new UnauthorizedAccessException("Source job or target is not accessible.");
            if(r.IsDBNull(0)||!Guid.TryParseExact(r.GetString(0),"N",out var guid)||guid==Guid.Empty)
                throw new InvalidOperationException("Source target has no stable AD object GUID.");
            objectKey=Key(guid);domain=r.GetString(1);scope=r.GetString(2);prefix=r.GetString(3);
        }
        const string criteria="""
            FROM targets t JOIN jobs j ON j.id=t.job_id
            WHERE t.object_guid=$guid AND t.object_guid IS NOT NULL AND t.checked_utc IS NOT NULL AND t.status<>'Pending'
              AND j.owner_key=$owner AND j.domain=$domain COLLATE NOCASE
              AND j.base_dn=$scope COLLATE NOCASE AND j.prefix=$prefix COLLATE NOCASE
            """;
        SqliteCommand Query(string sql)
        {
            var cmd=Command(db,sql,tx);
            cmd.Parameters.AddWithValue("$guid",objectKey);cmd.Parameters.AddWithValue("$owner",ownerKey.ToUpperInvariant());
            cmd.Parameters.AddWithValue("$domain",domain);cmd.Parameters.AddWithValue("$scope",scope);
            cmd.Parameters.AddWithValue("$prefix",prefix);return cmd;
        }
        int total;
        using(var count=Query("SELECT count(*) "+criteria))
            total=Convert.ToInt32(count.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture);
        var observations=new List<EnterpriseBiosObservation>();
        using(var page=Query("SELECT t.job_id,t.target,t.status,t.manufacturer,t.model,t.bios,t.settings,t.hresult,t.checked_utc "+criteria+
            " ORDER BY t.checked_utc DESC,t.job_id,t.target LIMIT $limit OFFSET $offset"))
        {
            page.Parameters.AddWithValue("$limit",limit);page.Parameters.AddWithValue("$offset",offset);
            using var r=page.ExecuteReader();
            while(r.Read())observations.Add(new(Guid.ParseExact(r.GetString(0),"N"),r.GetString(1),Guid.ParseExact(objectKey,"N"),
                r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetInt32(6),r.IsDBNull(7)?null:r.GetInt32(7),r.GetString(8)));
        }
        tx.Commit();
        return new(Guid.ParseExact(objectKey,"N"),total,observations.ToArray());
    }

    private static (string Target,Guid? ObjectGuid)[] Pending(SqliteConnection db,Guid id)
    {
        using var cmd=Command(db,"SELECT target,object_guid FROM targets WHERE job_id=$id AND status='Pending' ORDER BY target LIMIT 200");
        cmd.Parameters.AddWithValue("$id",Key(id));using var reader=cmd.ExecuteReader();var result=new List<(string,Guid?)>();
        while(reader.Read())result.Add((reader.GetString(0),reader.IsDBNull(1)?null:Guid.ParseExact(reader.GetString(1),"N")));
        return result.ToArray();
    }
    private static bool AuthenticationFailure(int? hr)=>hr is int value&&unchecked((uint)value) is
        0x8007052E or 0x8009030C or 0x8009030E or 0x80090322 or
        0x8007052F or 0x80070530 or 0x80070531 or 0x80070532 or 0x80070533 or
        0x80070701 or 0x80070773 or 0x80070775;

    public async Task<EnterpriseInventoryProgress> RunAsync(Guid id,DirectoryInventoryReport current,string prefix,string ownerKey,
        Func<string,RemoteInventoryReport> scan,int parallelism=4,IProgress<EnterpriseInventoryProgress>? progress=null,
        CancellationToken cancellation=default)
    {
        if(parallelism is <1 or >RemoteBatchInventory.MaxParallelism)throw new ArgumentOutOfRangeException(nameof(parallelism));
        var allowed=AuthorizedIdentities(current);
        using var gate=Writer();using var db=Open();var job=Get(db,id);
        if(!job.OwnerKey.Equals(ownerKey,StringComparison.OrdinalIgnoreCase)||
            !job.Domain.Equals(current.Domain,StringComparison.OrdinalIgnoreCase)||
            !job.BaseDn.Equals(current.BaseDn,StringComparison.OrdinalIgnoreCase)||
            !job.Prefix.Equals(prefix,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Job account or AD scope differs from the current authenticated roster.");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        int authFailed=0;
        RemoteInventoryReport GuardedScan(string target)
        {
            var report=scan(target);
            if(AuthenticationFailure(report?.Diagnostic?.HResult))
            {
                Interlocked.Exchange(ref authFailed,1);
                stop.Cancel();
            }
            return report!;
        }
        while(!stop.IsCancellationRequested)
        {
            var pending=Pending(db,id);
            if(pending.Length==0)break;
            var permitted=new List<string>();
            var completed=new List<RemoteInventoryReport>();
            foreach(var target in pending)
            {
                if(target.ObjectGuid is not Guid previous)
                    completed.Add(new("Unbound","Old job without AD object GUID. Create a new job.",target.Target));
                else if(!allowed.TryGetValue(target.Target,out var currentId))
                    completed.Add(new("Skipped","Account absent, disabled or no longer eligible.",target.Target));
                else if(previous!=currentId)
                    completed.Add(new("IdentityChanged","AD account GUID changed; create a new job.",target.Target));
                else permitted.Add(target.Target);
            }
            if(permitted.Count>0)
            {
                var batch=await RemoteBatchInventory.RunAsync(permitted,parallelism,GuardedScan,null,stop.Token).ConfigureAwait(false);
                completed.AddRange(batch.Results.Where(r=>r.Status!="NotStarted"));
            }
            using(var tx=db.BeginTransaction())
            {
                using var update=Command(db,"""
                    UPDATE targets SET status=$state,manufacturer=$maker,model=$model,bios=$bios,
                        settings=$settings,hresult=$hr,checked_utc=$utc WHERE job_id=$id AND target=$target AND status='Pending'
                    """,tx);
                foreach(string key in new[]{"$state","$maker","$model","$bios","$settings","$hr","$utc","$id","$target"})
                    update.Parameters.AddWithValue(key,DBNull.Value);
                foreach(var row in completed)
                {
                    update.Parameters["$state"].Value=row.Status=="NotLenovo"&&row.Diagnostic?.Manufacturer==RemoteMaker.Unknown?
                        "UnknownManufacturer":row.Status;
                    update.Parameters["$maker"].Value=Text(row.Inventory?.Manufacturer);
                    update.Parameters["$model"].Value=Text(row.Inventory?.Model);
                    update.Parameters["$bios"].Value=Text(row.Inventory?.BiosVersion);
                    update.Parameters["$settings"].Value=row.Inventory?.Settings.Length??0;
                    update.Parameters["$hr"].Value=(object?)row.Diagnostic?.HResult??DBNull.Value;
                    update.Parameters["$utc"].Value=Stamp(row.Diagnostic?.CheckedUtc??DateTimeOffset.UtcNow);
                    update.Parameters["$id"].Value=Key(id);update.Parameters["$target"].Value=row.Target.ToLowerInvariant();
                    if(update.ExecuteNonQuery()!=1)throw new InvalidDataException("Queue target changed while recording observation.");
                }
                tx.Commit();
            }
            job=Get(db,id);
            try{progress?.Report(new(job,"Checkpoint saved."));}catch{}
            if(completed.Count==0)break;
        }
        job=Get(db,id);
        return new(job,Volatile.Read(ref authFailed)!=0?"Authentication failure: paused; inspect credentials before resuming.":
            cancellation.IsCancellationRequested?"Paused: completed checkpoints retained.":
            job.Pending==0?"Finished. Review unavailable, skipped and partial devices.":"Stopped; pending targets retained.");
    }
}

