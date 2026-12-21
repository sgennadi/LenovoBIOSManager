# Enterprise inventory service (development pilot)

The existing packaged CLI now includes an opt-in Windows Service Control Manager (SCM) host for one saved **read-only** inventory job. It is not a service installer, a recurring scheduler, or an elevated deployment mechanism. The previous GUI, CLI, database schema and existing job rules remain unchanged.

## Identity and prerequisites

- Use an explicitly provisioned, least-privilege Windows/domain operator account with its own initialized local application profile on a fixed local drive. It must already be authorized for the relevant AD scope and remote read-only WMI. The host rejects LocalSystem, LocalService, NetworkService, guest/anonymous and in-process alternate credential sessions. No passwords or service credentials are stored by the application.
- Create the exact inventory job using the existing `enterprise-inventory-plan` command under that same Windows identity and profile. A GUI job created using explicit alternate domain credentials is not transferable to the service. The service cannot create, migrate or search for jobs to run. A different account cannot claim a job by knowing its GUID.
- Use an existing schema-v4 SQLite inventory. All completed checkpoints remain in the original account's local database. Existing writer exclusion and authorized scope/AD object GUID checks still apply.
- For an explicit DC, use a FQDN within the saved job's DNS domain. The worker accepts 1–8 parallel reads. `auto` uses the existing authenticated controller discovery.
- Install only from an independently approved, locally protected package (not a writable network share), with an administrator-provisioned service identity and Application event log source. Do not configure automatic failure restart or a periodic trigger at this stage.

## Local readiness check

Run as the intended Windows operator account:

```text
LenovoBIOSManager.Cli.exe enterprise-inventory-service-check <job-guid> <auto|DC-FQDN> <1-8> --silent
```

The check does not contact LDAP/WMI, create a database, migrate it or scan devices. It reports the job's current status, and refuses a wrong owner. It is not proof of successful live domain authentication.

## Host entry point

The service is named `LenovoBIOSInventory`. This command is accepted only when launched by SCM:

```text
LenovoBIOSManager.Cli.exe enterprise-inventory-service <job-guid> <auto|DC-FQDN> <1-8> --silent
```

The service runs only that job once. Before any scan, the existing code revalidates the complete authenticated directory roster. An already finished job makes no network request. Completion, interrupted reads, authentication rejection or errors end the invocation without automatic retry. SCM stop signals cancellation; active native calls may take time to finish. A two-minute graceful shutdown budget is configured; forced process termination may lose the active uncommitted batch, but committed database checkpoints are retained. Never claim that status observations authorize firmware changes.

Application event logging contains the job identifier, aggregate counters and a sanitized completion reason or exception type. The source must be provisioned and verified during the real service-account pilot. Saved results and service readiness remain bound to the original owner. Central multi-operator viewing and recurring scheduling are later work.

## Acceptance

The synthetic tests verify exact job/identity selection, cancellation, isolation, finished jobs, invalid parameters and no database creation or migration; the Windows build also checks that ordinary interactive invocation is refused. These checks do not certify SCM lifecycle, event-log access, a dedicated service account/gMSA profile or live Lenovo/AD inventory. Do not deploy or enable automatic start until those have passed on an authorized pilot. No automatic installer is included in this stage.
