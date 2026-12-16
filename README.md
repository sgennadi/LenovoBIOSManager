# Lenovo BIOS Manager 0.1.1-preview.1 (development)

Independent, unofficial C# implementation for local Lenovo firmware inventory. No Lenovo source code included. Release candidate for controlled pilot testing; Windows CI and simulated tests are not production hardware acceptance. Windows 10/11 x64, .NET 10 SDK for build. The GUI uses WPF with PerMonitorV2 DPI awareness, the CLI uses native .NET and System.Management (no PowerShell runtime needed). Network access is used for explicitly requested catalog, media, application release, remote inventory and reporting workflows; read the relevant sections before use.

## Enterprise inventory development

Open **Dashboard → Saved inventory** to select a local AD scope and job without connecting to AD. The view lists only the current operator’s scopes and keeps each scope separate. It opens an existing schema v4 database in read-only mode. Back up older databases before upgrading through Inventory jobs. The CLI dashboard uses the same read-only mode.

You can also open **Computers → Fleet actions → Inventory jobs → Fleet dashboard** to review a saved job. The dashboard reads all pages of that job regardless of the results filter. Select **Refresh** to include new checkpoints. A retry job covers only its own targets. Saved results describe the time of inventory and cannot establish current connectivity.

| View | Counted devices |
| --- | --- |
| Status | All targets, including pending and skipped |
| Models | Complete and partial Lenovo reads by reported model |
| Firmware | The same reads grouped by model and BIOS version, including missing values |
| Diagnostics | Review and skipped results by status and hexadecimal HRESULT |
| Changes | Lenovo reads grouped as Changed, Unchanged, No baseline or Unknown BIOS |

Changes uses the latest strictly earlier known Lenovo BIOS version for the same AD object GUID, operator, domain, base DN and prefix. It compares version strings and cannot establish upgrade direction or installation success. Each percentage uses all included devices in that view as its denominator. Each request reads one consistent SQLite snapshot. Pages may change while a job is running.

For JSON use `enterprise-inventory-dashboard <job-guid> <status|models|firmware|diagnostics|changes> <offset> <1-500> --silent`. Offset counts groups from zero. The report includes job counters, observation times, the total number of groups and devices included. The dashboard keeps schema v4 and uses the same operator check as the inventory history.

- **BIOS history** shows saved observations for the selected computer across inventory and retry jobs, including firmware version, model, status and timestamp. History is matched by stable AD object GUID, scoped to the same operator, domain, base DN and prefix; a recreated account is not linked to its predecessor. The window and `enterprise-inventory-history <source-job-guid> <computer-FQDN> <offset> <1-500> --silent` read SQLite only. Differences in observed BIOS versions are not proof of a successful firmware update. Schema v4 adds a history index while retaining earlier observations and counters. Older applications cannot open v4; back up the database before upgrading.

- **Retry unavailable** (GUI) and `enterprise-inventory-retry <source-job-guid> <auto|DC-FQDN> --silent` (CLI) create a separate, read-only job after a fresh authenticated AD lookup. Only unavailable/partial observations for the original unchanged AD object GUID can qualify. Access denied, known account/authentication errors, skipped objects, identity mismatches and non-Lenovo devices are excluded. Original results remain intact. Retry is explicitly started; the command does not launch WMI reads, and an unfinished source must be resumed first. Account lockout and related account failures stop the current queue. No additional database migration.


- SQLite schema v3 migrates v1/v2 inventories while retaining stored observations and original AD GUIDs. Transactional counters and indexed status pages avoid re-aggregating an entire job at each checkpoint. The fleet results window and CLI support All, Pending, Complete, NotLenovo and Review; CLI accepts `--filter review` before `--silent`, while the old unfiltered invocation retains its output shape. Review groups all other terminal statuses, not just network failures. Existing scan concurrency and authorization limits are unchanged. Back up the inventory database before upgrade; older builds cannot open schema v3.

- Scale fixtures create and page a 100,000-target SQLite job, verify bounded workers and checkpointed cancellation, fully process a 2,401-target simulated job with resume, and exercise the WPF New job / Pause / Resume workflow using inert providers. These are synthetic scale tests, not live AD latency or firmware acceptance.

- LDAP roster requests objectGUID, uSNChanged and replicated lastLogonTimestamp. The Computers view shows approximate AD last-logon date and supports recent/90/120/180/365-day/unknown filters; this is not a live network signal. Each enterprise queue target is bound to its original AD object GUID, not merely a hostname. A disabled/removed/recreated account or an old unbound job is not scanned on resume. A schema migration preserves prior observations. The first GUI roster load reads all attributes. Subsequent **Refresh AD** requests check membership across the selected scope using objectGUID, uSNChanged and the returned DN. Full details are fetched only for new, changed or moved records, in batches of 100. Objects no longer in scope disappear. More than 500 changes, inconsistent observations or a different operator, controller, invocation ID, domain, OU or prefix require a full read. The cache belongs to one window and is reset at sign-in. Hold Shift while clicking **Refresh AD** to force a full read. Enterprise planning, retry and resume always revalidate against a full authenticated roster. The refresh still enumerates membership and does not run in the background.

- Headless CLI supports enterprise-inventory-plan, enterprise-inventory-list, enterprise-inventory-run, enterprise-inventory-status and enterprise-inventory-results (see --help). Plan only reads the explicitly selected AD scope and creates a persistent job; run resumes only after fresh authenticated scope validation. CLI uses the current Windows identity, so jobs created with alternate GUI credentials cannot be resumed silently under a different account. Ctrl+C saves completed checkpoints; an authentication failure pauses the queue. CI checks SQLite loading from the published single-file CLI. Development builds use a distinct version; the reviewed RC2 source and archive are unchanged.

- Computers > Fleet actions > Inventory jobs opens the persistent queue for every eligible computer matching the current filters across all roster pages. New job saves the selection; Start / Resume re-reads the exact AD scope using one fixed credential snapshot for LDAP and subsequent WMI. Saved jobs are listed only for the same operator/domain/base DN/prefix. Results are paginated from SQLite; pause stops queued requests and persists returned observations. The initial implementation has four default workers, maximum eight, to avoid changing existing remote WMI concurrency guarantees. No service or unattended credential storage yet.

- Separate read-only persistent SQLite inventory queue for up to 100,000 authorized AD targets; checkpoint transactions of at most 200, pause/resume after interruption, exact operator/domain/OU/prefix binding, skip no-longer-eligible targets, stop on authentication errors. Initial results store only compact metadata and status, not raw BIOS settings or passwords. Existing write/batch limits unchanged. LDAP roster has a 100,000-entry/512-page/5-minute safety budget and rejects ambiguous/repeated paging evidence; partial lists cannot create/resume enterprise jobs. This development stage still needs CI and live scale tests.

## Changes in rc.2

- WIM remount startup verification now distinguishes Microsoft's WIM-mount reparse tag (0x80000008) from symlinks, junctions and unrelated offline files. Inspect each Windows/System32 path component in the private mount and hash the projected file contents. The exception is not applied to external source or destination paths. This addresses the native read-only remount fixture failure; no startup automation or credential embedding is added.

- Native Windows CI now exercises DISM mount, commit and read-only remount of a private nonbootable WIM fixture, checks original and injected payload hashes, verifies the unchanged source and refuses unexpected WinPE startup file changes. If the technician machine already contains a matching standard AMD64 ADK WinPE add-on and built CLI, the integration also runs the actual injection path against a separate WIM copy. Otherwise it explicitly reports real ADK injection NOT TESTED. No actual boot is attempted. Production injection records and checks unchanged startnet.cmd and winpeshl.ini before commit and after read-only remount.

- ADK-assisted WIM preparation now includes the complete optional StorageWMI dependency chain when all missing neutral and installed-language CABs are available. Installation follows WMI, NetFX, Scripting, PowerShell, StorageWMI, with the existing DISM applicability, architecture, version and read-only remount checks. If any optional CAB is missing, retain the required WMI/NetFX baseline and Win32 USB discovery. Do not install a partial optional dependency chain. The manifest records StorageWmiChainVerified. See https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/winpe-add-packages--optional-components-reference.

- Native WinPE CLI also incorporates the 0.1.7/0.1.8 provisioning inventory workflow. Run X:\LenovoBIOSManager\LenovoBIOSManager.WinPE.exe inventory-usb --silent after wpeinit; optionally specify --drive D: before --silent. On any readable Lenovo, capture exact native CurrentSetting rows and model/MTM, BIOS, password-state and SDBM observations, plus WMI classes, to a unique unapproved inventory bundle beside the executable. Copy to Lenovo-BIOS-Exports on a confirmed USB DATA volume, preferring a uniquely labeled Ventoy data volume if several confirmed USB volumes exist. Exclude system/X: drives, EFI labels, tiny volumes and non-USB fixed disks. Removable-only fallback requires an explicit drive. No unambiguous destination means retain local inventory and return exit code 2; use a listed drive or copy manually before reboot. Each file is created exclusively and read back. No approved M70t Gen 4 profile is inferred; no settings are changed, no passwords tested, no embedded credential copied, and no automatic reboot. The existing initial SVP command still requires positively verified SDBM. Optional StorageWMI is used when available; Win32 USB associations are the fallback. Physical WinPE/Ventoy testing remains required.

- WinPE ISO path handling incorporates the standalone Lenovo BIOS Provisioning 0.1.6 startup fix: compute a default log directory only after arguments are parsed, anchor it to the executable with an assembly-path fallback, and accept an explicit absolute local log directory. With the current bundled CLI, run X:\LenovoBIOSManager\LenovoBIOSManager.WinPE.exe audit --log-directory X:\LenovoBIOSManager\Logs --silent after WinPE initialization. The audit --silent command also works from a different working directory and creates a unique UTF-8 JSON observation in the executable's Logs subdirectory. It is read-only; no INI profiles, passwords or startup automation are imported. Logs on X: disappear after reboot. ADK wrappers capture their absolute directory before DandISetEnv and restore it afterward; /bootex and existing ISO verification remain unchanged.

- Application-scoped blue-gray selection and control accents, independent of Windows accent color (native high contrast is respected).
- Startup credential view: configure optional AD credentials and/or an existing global BIOS SVP, or Skip all. AD connection loads the directory roster; BIOS credentials are not tested or written at startup. Passwords remain session-only. Both settings are editable later.
- Computers: selecting a single eligible AD row automatically reads BIOS by default. A 350 ms delay coalesces rapid selection changes. Turn off Auto-read BIOS for manual mode. No automatic reads from manual target typing, multi-selection, filtering, page loading or status observations. No automatic writes.
- Separate Manufacturer column and filter using verified Windows identity and actual WMI evidence; no manufacturer guessed from AD names or no response.
- Resizable Computers / remote BIOS result panes and Expand BIOS / Restore computers. Edit / Apply stays outside diagnostics, with the exact reason when blocked. Diagnostics and raw JSON collapse independently.

## Changes in rc.1

- Local and remote batch editing: choose independent supported rows, review exact device-reported options, change only selected values and call Save once. Existing single-row workflow is retained. Remote Apply supports existing SVP via Opcode/Legacy, isolated device-specific password overrides, and protected identity/boot-bound journals. No automatic retry, reboot, rollback or unrestricted writes.
- Eligible ThinkCentre/ThinkStation systems without the selection API can use strictly parsed embedded Optional choices for direct single-device editing. Additional documented names are BootUpNumLockStatus (On/Off) and OptionKeysDisplay (Enabled/Disabled). Security, boot-order and storage changes remain outside the write list.
- BIOS profile deployment plans, local dispatch, read-only result collection, independent profile dashboard, protected SMB delivery and reporting-only client tasks are integrated. No unattended protected-profile Apply or remote firmware flash is authorized by reporting.
- Application Updates reuse verified archives, retain existing installations and verify the expected new responsive main window before closing the previous session.
- Expanded Windows CI and test fixtures, including actual packaged GUI startup. Real hardware and domain acceptance remain required. See [Release candidate pilot](docs/Release-Candidate.md) and [Preview pilot acceptance](docs/Preview-Pilot.md).

## Changes in preview.7

- Guided application update in Settings: opening Application Updates checks the current channel (preview for prerelease builds). Select the independently approved archive SHA-256 and existing protected NTFS parent, then Download and prepare. Exact newer GitHub release metadata is refreshed; a bounded HTTPS release-CDN redirect policy, exact asset size, pinned SHA-256 and fixed ZIP layout are checked. The archive is retained, and the new version is staged and fully verified in a separate protected directory. Existing versions are never overwritten. A different pin, channel, parent or new check invalidates preparation. Opening a prepared version requires confirmation and another full installed-file verification; no automatic process launch, BIOS change or unattended trust approval. Advanced retains manual ZIP review, staging and rollback. No startup network check outside the explicitly opened Updates window.
- Consolidate local Smart BIOS Update: one explicit catalog/hardware check also collects preflight observations. Choose the exact package (a sole candidate is preselected for review, never assumed applicable); independently approve the package and signer-certificate SHA-256 and protected destination. One Download and verify action refreshes the catalog, uses the existing pinned download and Windows trust checks, then runs the existing full installer inspection including fresh preflight and protected-path validation. A changed candidate, pin, destination or new check invalidates approval. Only explicit vendor review and final confirmation invoke the existing installer launch service, which repeats all checks. No automatic flash, restart, retry, encryption change or remote update. Advanced retains standalone preflight, signature inspection, review-only download and existing-package review. Synthetic tests do not certify real packages or hardware.
- Embed Firmware / history, Pilot / acceptance and Infrastructure in one Dashboard workspace. Each pane retains its own source folder and snapshot, without conflating unsigned evidence with firmware history or acceptance. No import on navigation; explicitly enabled auto refresh runs only while the firmware pane is visible and enabled. Active imports keep cancellation reachable and block concurrent dashboard or main-window operations.
- Smart Diagnostics separates Windows WMI connection, validated Windows identity, manufacturer, Lenovo namespace connection and explicit BIOS-setting read. The computer roster includes a separate BIOS-read column; the selected computer's access observation and last explicit BIOS read retain their own timestamps. Exact HRESULT and stage guide troubleshooting without inferring an offline machine or recommending weakened authentication. Structured live evidence is UI-only; serialized legacy CLI/batch report schemas remain unchanged.
- Six-section main workspace: Computers, BIOS Settings, BIOS Updates, Dashboard, WinPE / PXE and Settings. The AD roster is embedded instead of opening a second inventory window; the local computer is a pinned entry with explicit local Scan. Entering a page alone performs no BIOS or LDAP query; successful Domain Session connection automatically loads the directory roster, and Refresh AD uses the current credentials.
- One shared session status, grouped credentials, application update and theme controls, grouped reporting and infrastructure tools. Existing task-specific review, deployment, dashboard and media dialogs remain available, as do the existing CLI and WinPE commands.
- Open a firmware value list to retrieve supported options only when needed. Successful explicit API results are cached for the exact local inventory and setting name; a new inventory clears the cache. Embedded desktop options continue to populate without queries. Fresh pre-write checks and existing allow-lists are unchanged.
- Single-target remote Read BIOS may take priority during status checks: cancel queued observations, reserve one of eight read slots for the selected computer and let in-flight observations return. Batch reads still require idle status checks.
- Structured read-only remote settings and identity summary; raw JSON and diagnostics collapsed by default. One Export action opens Copy/Save choices. Remote results cannot populate local writable inventory.
- Native WPF fixtures cover navigation, choice caching, priority read and separation of local/remote state.

This work is a GUI consolidation stage, not new remote firmware-write support. Specialized dialogs, report schemas, package trust review, reboot policy and firmware write authorization remain separate. Real Lenovo/AD acceptance and real DPI transitions remain outstanding.

## Changes in preview.6

- Automatically load the authenticated AD computer roster after connection, including a blank server-side prefix; paged LDAP with a separate 10,000-entry cap. Local search, OS, account and observed-status filters. Automatic bounded checks of the first or explicitly selected page (50 computers, max eight workers), with stop/refresh controls. Distinguish namespace access, authorization refusal, no response, identity mismatch and untested status without reading BIOS settings.
- Manual remote computer entry by short name, FQDN, IPv4 or IPv6, without AD search. Short names use a known AD DNS domain; IPs require a reverse name that resolves back to the input address. Preserve explicit Kerberos and remote identity verification; no scan while editing or selecting.
- Shared GUI BIOS Password session, independent of Windows domain credentials: global default and this-computer override for supported local single-setting, profile and existing-SVP rotation operations. Individual password requested after a firmware authorization rejection; no automatic second attempt.
- Global GUI Domain Session: one validated domain account for AD discovery, OU navigation, search and remote WMI inventory. Session-only password, exact DNS domain scope, signed/sealed Kerberos LDAP and WMI packet privacy; no authentication downgrade or persisted password.
- Remote WMI diagnostics identify the failed stage, namespace and HRESULT without raw credential-bearing error text.
- Explicit local Scan and remote Read BIOS; selection alone does not scan computers. Consolidated single/multiple-target reading and collapsed fleet actions.
- Shared multi-resolution application icon, primary action glyphs, versioned window titles and actionable Apply-disabled reasons.
- Local ThinkCentre/ThinkStation embedded Optional choices without GetBiosSelections: display clean current value and already-read choices without another WMI call; hide redundant Read choices button.
- Separate local single-setting write pilot for the existing Wake-on-LAN/AC recovery allow-list. Password-free or SVP-only with opcode; exact approved raw row, bound method schemas, backup, second inventory verification, no automatic retry, fallback or reboot. Existing CLI, profiles, remote and WinPE write policies unchanged.
- Native WPF selection workflow and simulated desktop write/failure tests passed feature CI #114; existing acceptance, native Windows and packaging checks retained.

Preview.6 remains experimental. Physical Lenovo desktop firmware, live alternate-account LDAP/WMI, actual domain isolation, OS DPI transitions and controlled deployment/rollback remain unverified. Test only on authorized pilot hardware. A successful Save still requires manual restart and verification.

## Changes in preview.5

- Pilot Acceptance Manager (Dashboard → Pilot results / acceptance → Pilot acceptance): a 15-case manual checklist, all initially NotTested, bound to the independently reviewed tested version and ZIP SHA-256.
- English WPF editor and silent CLI template/check commands, bounded local evidence import, exact SHA-256 matching, create-only saves and external manifest change detection.
- Native Windows CI exercises actual WPF bindings and click handlers for local checklist creation, edits, evidence staging, save, reopen, tamper detection and invalidation. Only file-selection and discard-confirmation dialogs are substituted with fixture paths.
- Published CLI integration verifies an all-NotTested template, exact manifest digest and ManualReviewRequired.
- 29 window types across three themes; existing native Windows and simulated firmware coverage retained.

Preview.5 is for controlled pilot testing only. It cannot authenticate manual claims, approve Stable or authorize firmware writes. Real Lenovo hardware, live domain authentication and isolation, actual OS DPI transitions and controlled deployment/rollback still require physical pilot acceptance. No firmware write or reboot policy changes.

## Changes in preview.4

- Read-only hardware pilot evidence (model, BIOS, known WMI classes, password-state mask, bounded selection observations).
- Read-only domain pilot evidence from an independently pinned reporting plan; exact roster and SID checks through existing Kerberos LDAP, own-folder SMB read under LocalSystem only.
- Pilot Results Dashboard in Advanced, plus silent CLI import, model/BIOS grouping, filters, duplicate detection, diagnostics and JSON snapshot export.
- Explicit manual Stable review; unsigned reports are not unique device identities or authenticated acceptance.
- English interface only. Firmware write allow-lists, approval and reboot behavior remain unchanged.

Preview.4 is for controlled pilot testing only. Physical Lenovo, live domain computer-account SMB authentication/encryption, actual OS DPI switching and controlled deployment/rollback remain unverified. Use the pilot acceptance guide at https://github.com/sgennadi/LenovoBIOSManager/blob/main/docs/Preview-Pilot.md and review all evidence before sharing.

## Changes in preview.3

- Native Windows CI verifies a disposable LocalSystem task registration, execution and cleanup.
- Native SMB fixtures verify encrypted temporary share creation, real UNC report delivery, conflict preservation and pending-report recovery after share recreation.
- Effective NTFS and SMB isolation tests use two temporary unprivileged local accounts; server-side evidence checks the exact SMB client identity, open report path and encrypted SMB 3.x session.
- English interface only. No new firmware write permissions or automatic reboot policy changes.

Preview.3 remains experimental. The fixtures are isolated and do not establish real domain computer-account/Kerberos authorization, physical Lenovo firmware or actual system DPI transitions. See [pilot acceptance](docs/Preview-Pilot.md).

## Changes in preview.2

- Correct native Task Scheduler missing-task HRESULT handling and Unicode XML submission for reporting task validation and creation.
- Shared per-file reporting delivery with preserved pending reports, identity and job scope checks, and idempotent recovery.
- Stateful synthetic Lenovo BIOS, firmware and enterprise delivery tests.
- Native Windows regression coverage for protected NTFS staging, report delivery, Task Scheduler validation-only and WPF window/theme smoke tests.
- No changes to firmware write allow-lists or automatic reboot policy. English interface only.

At the time of preview.2, actual SYSTEM task execution and native SMB isolation were not yet covered by CI.

## Build on Windows

Install the .NET 10 SDK or Visual Studio with .NET desktop development. Run build.cmd (NuGet access required). The script runs simulated tests and publishes self-contained x64 GUI and CLI into out\GUI and out\CLI. A GitHub Actions workflow is included. The project is not signed. Open LenovoBIOSManager.slnx in Visual Studio 2026.

## First pilot: read only

The noninteractive local pilot collector is available:

    LenovoBIOSManager.Cli.exe pilot-evidence --silent > Pilot-Standard.json

It reports bounded read-only inventory and allow-listed selection observations without raw setting values or exception text. Review the firmware-reported identity fields before sharing. See [pilot acceptance](docs/Preview-Pilot.md); Observed is not permission to write or proof of hardware acceptance.

1. Start out\GUI\LenovoBIOSManager.exe normally. It queries local WMI for hardware identity, BIOS version, Lenovo classes, settings, and password state. Non-Lenovo computers are not queried for vendor WMI.
2. Search settings or export a new JSON inventory. Existing export files will not be overwritten.
3. In BIOS Settings, use Scan, inspect Diagnostics and select a setting. Open its value list to request supported firmware selections when needed; selection alone never requests WMI. Missing selections do not indicate lack of all BIOS support.
4. Collect inventories from several ThinkCentre M-series models before enabling any writes. Treat inventory JSON as internal information; it contains machine model and firmware configuration, not password values.

CLI examples (CMD):

    LenovoBIOSManager.Cli.exe scan
    LenovoBIOSManager.Cli.exe scan --json
    LenovoBIOSManager.Cli.exe export BIOS.json
    LenovoBIOSManager.Cli.exe selections WakeOnLAN
    LenovoBIOSManager.Cli.exe plan WakeOnLAN Enable
    LenovoBIOSManager.Cli.exe compare Reference.json Current.json
    LenovoBIOSManager.Cli.exe verify Reference.json

Exact names and choices depend on the BIOS. The examples are not universal. Exit codes: 0 = successful inventory/plan/export or firmware acknowledged save, 2 = unavailable/blocked/invalid arguments, 3 = error or ambiguous firmware state.

## Capability diagnostics for ThinkCentre / ThinkPad / ThinkStation

The scan records product name and family hints, probes key WMI class definitions if class enumeration misses them, and decodes the reported password bit mask without reading any password. A detected class is evidence of its presence only, not permission or successful operation. Mixed certificate/password flags and undocumented bits are marked ambiguous. Nonzero or unknown password state and scan warnings still block writes.

On certain desktop firmware, CurrentSetting carries an explicitly labelled Optional section. The local GUI separates a strictly parsed current value and available choices from the raw row and displays the options on selection without another WMI request. Raw inventory and export are unchanged. A separate local single-setting pilot supports an identified ThinkCentre/ThinkStation without GetBiosSelections, only for the existing Wake-on-LAN/AC recovery allow-list, complete unambiguous inventory, exact current/desired values and supported methods. Password-free or SVP-only with opcode are the supported authentication modes; no legacy-password fallback. Malformed, duplicate, missing or changed options, ambiguous machine family and other protection modes remain blocked. Other profiles, CLI, remote and WinPE write policies are unchanged. See the local desktop pilot section.

    LenovoBIOSManager.Cli.exe capabilities
    LenovoBIOSManager.Cli.exe inspect-setting WakeonLAN

Both commands are read-only. The exact setting name depends on firmware. Legacy machines lacking the selection API still cannot be changed by the pilot.

## BIOS Password Manager (existing SVP rotation pilot)

Open **Passwords** in the GUI on a non-production Lenovo. The read-only CLI command is:

    LenovoBIOSManager.Cli.exe password-status

The pilot requires a known machine family, an existing supervisor password, complete inventory and a supported singleton WMI method with one string parameter. It uses the newer Opcode API when available, with the additional desktop authentication step for ThinkCentre and ThinkStation; ThinkPad omits that step. Legacy mode is available only if Opcode is not detected, with ASCII/US keyboard parameters. There is no fallback after an attempted call, automatic retry, reboot, initial password setting, clearing or POP/SMP/disk/certificate modification. The limited input policy excludes separators and controls, uses an 8-character minimum for new Opcode passwords and 6 for legacy; actual firmware password policy can be more restrictive. Legacy accepts alphanumeric only. The application stops on any unacknowledged method return, suppresses raw exception/result details, and disables further BIOS writes in the GUI session after an attempt. The ordinary BIOS write mutex is shared.

Passwords are collected only in masked GUI fields, never passed via CLI arguments, written to files or explicitly logged. Managed strings, OS/WMI provider traces and process/native memory cannot be guaranteed free of cleartext during the operation. Do not collect process dumps or enable verbose WMI tracing while rotating passwords. A firmware acknowledgment is not proof that the new password works; retain the old and new values securely until physical verification. Automated tests use synthetic credentials and a simulated invocation delegate, not real BIOS password changes. The initial-password System Deployment Boot Mode workflow is outside this pilot.

Reference: https://docs.lenovocdrt.com/ref/bios/wmi/wmi_guide/

## Apply one BIOS setting with an existing SVP (experimental)

On a test Lenovo, select a pilot setting, read the exact firmware-reported choices, and choose a different value. When eligible password protection is present, the main window offers Apply with SVP. The password is entered in a masked dialog; no credential command-line arguments are supported. Read-only capability detection is available through:

    LenovoBIOSManager.Cli.exe auth-setting-status

The protected path is separate from the password-free write policy. It requires a complete, known Lenovo family and BIOS, an existing SVP, no disk/certificate/unknown password flags, the exact selection API, and known supported WMI method schemas. Modern mode stages the setting, supplies SVP through the Opcode interface and saves. Legacy mode includes the existing password with the ASCII/US parameters when staging and saving. There is no fallback after any invocation and no automatic retry. The tool supports a deliberately limited ASCII password subset; passwords containing command delimiters are rejected. Firmware may impose additional restrictions.

All required method instances/schemas are inspected before mutation. The service shares the BIOS write mutex, rescans, checks choices, writes an inventory backup without the supplied password, rescans again and applies just one setting. Failed stage/authentication stops before Save; unknown or failed operations may leave pending changes and must be inspected. Successful Save requires a manual reboot and verification. Other firmware tools cannot be excluded by the application's mutex. Begin from a clean reboot. No BIOS password change, certificate authentication, security/boot/storage-setting changes or automatic reboot are included in this path. Protected batch application is separately available in the Profiles GUI. The original authenticated path and batch/profile path still require GetBiosSelections; the separate local desktop pilot is described below. Passwords are not explicitly logged or saved; temporary cleartext in managed memory and OS/WMI buffers cannot be eliminated. Tests simulate method sequences and failure paths; they do not exercise actual firmware or validate a real supervisor password.

Reference: https://docs.lenovocdrt.com/ref/bios/wmi/wmi_guide/

## Smart BIOS Update (local computer)

Open BIOS Updates, then Smart BIOS Update and Check BIOS update. This collects the local catalog and, for a complete candidate list, preflight observations. The existing standalone CLI remains available:

    LenovoBIOSManager.Cli.exe firmware-check
    LenovoBIOSManager.Cli.exe firmware-catalog 12AB 11

The first command uses matching machine type evidence from Win32_ComputerSystem and Win32_ComputerSystemProduct, and detects the Windows client build. The second is an explicit catalog lookup, not a local compatibility check. Only official download.lenovo.com HTTPS URLs are accepted. No redirect, external XML entity, authentication, arbitrary package host or executable launch is permitted. The parser limits XML size and record count. BIOS image-code revision comparisons are hints only, not authoritative version ordering. Unrecognized descriptors are reported as unavailable or partial; no catalog candidates does not establish that BIOS is current. Verify the exact product, supported machine types, release notes and prerequisites on Lenovo's support page. Catalog format fixtures are synthetic; live catalog response and actual hardware compatibility require validation. Local signature inspection is available separately. Catalog discovery itself does not launch an installer or modify firmware. A separate experimental interactive launch workflow is described below.

## Firmware package download for review

In Smart BIOS Update, choose the exact candidate and enter both independently approved package and signer-certificate SHA-256 values and a protected local NTFS destination. Download and verify downloads and inspects the selected package; blocked preflight prevents the guided installer workflow. Advanced / Download for review retains the independent read-only download path with the trusted package digest. CLI:

    LenovoBIOSManager.Cli.exe firmware-download PACKAGE_ID EXPECTED_SHA256 C:\Downloads

The current local catalog is refreshed; partial or ambiguous results and a changed GUI preview are rejected. The downloader accepts official Lenovo HTTPS EXE URLs only and uses the existing bounded, pinned download engine. It requires a local fixed NTFS directory, creates a new unique subdirectory without overwriting files, checks disk space, and reports download progress. The downloaded EXE gets an Internet Zone.Identifier stream and is checked by WinVerifyTrust and SHA-256. The GUI can cancel the transfer; the native signature check itself cannot be interrupted. Only a package with matching hash and Windows-accepted signature is retained with Review.json. Failure cleanup is best effort and any remaining files must not be executed. The supplied pin is not obtained automatically. Use a destination under your control. A catalog entry and trusted signature do not establish exact applicability, Lenovo publisher identity or safe flash conditions. No installer or firmware flash is launched, no reboot is requested. Tests cover selection policy and existing transfer fixtures; live Lenovo downloads need verification.

## Official Lenovo installer launch (experimental)

Use the guided Smart BIOS Update flow or **Advanced / Review existing package...** with a newly downloaded schema 2 package (original vendor filename retained). The interactive installer has a read-only CLI plan command. A separate unattended CLI workflow is described below:

    LenovoBIOSManager.Cli.exe firmware-install-plan PACKAGE_FOLDER PACKAGE_SHA256 SIGNER_CERTIFICATE_SHA256

The interactive launch pilot requires an elevated administrator, a fixed NTFS package folder with trusted administrator/SYSTEM/TrustedInstaller ownership and ACLs, no unexpected directory entries, and two independently established SHA-256 pins: exact package and Lenovo signer certificate. The normal user-owned download folder is intentionally not accepted for elevated execution; arrange an appropriately administrator-controlled location before downloading. Do not trust pins merely because the inspected file supplies them. The tool rechecks the unsigned local manifest against a fresh official catalog and actual local BIOS, requires a higher same-family revision hint, re-verifies Authenticode and both pins, and requires all local preflight observations to be complete. This narrow pilot blocks encrypted OS volumes, including protection suspended, and ambiguous model/version/power cases. It does not request BitLocker changes.

The operator must separately confirm Lenovo publisher identity, exact model applicability, power, version sequencing, release notes and all vendor prerequisites. The GUI displays a preliminary report, asks for explicit confirmation and reruns checks. An intent journal is written before process launch, preventing automatic reuse of that folder. The executable is launched through the normal Windows shell with its original filename, Internet-zone mark retained and **no arguments**: no silent, force, downgrade, password or reboot overrides. Lenovo's own installer can perform firmware updates or restart. The application does not monitor completion or claim successful flashing; it closes after a launch attempt. Mutexes cover the application's checks/launch only, not external tools or vendor child processes. Do not run other management tools until completion and verified restart. A failed/uncertain attempt is not automatically retried. No real package launch or flash is exercised in CI; this pilot is not suitable for production until hardware-validated.

## Silent BIOS package extraction (experimental)

The administrator must verify **the exact vendor package** supports the Lenovo extract-only switches before using this command. Do not run arbitrary BIOS installers with guessed options. The Lenovo.Client.Update Get-LnvDownload implementation uses /VERYSILENT, /DIR and /EXTRACT=YES. This pilot additionally passes /NORESTART; confirm this is supported by the exact package. No generic executable can guarantee an EXTRACT flag prevents flashing. For unknown packages use the vendor-documented manual extraction path instead.

    LenovoBIOSManager.Cli.exe firmware-extract C:\BIOS\Package PACKAGE_SHA256 SIGNER_SHA256 ThinkCentre-Flash-SCCM --silent

The command has no application UI, confirmation or elevation prompt. It requires an already elevated administrator or SYSTEM, an unused trusted NTFS package directory containing only a schema 2 Review.json and its original Lenovo EXE, independently verified package and certificate pins, and at least 5 GiB available for the conservative extraction pilot. It verifies the wrapper signature again, records ExtractionIntent.json, creates Payload, and invokes only the fixed extract-only arguments. It does not invoke any extracted file. The wrapper itself is executable code: its behavior and unattended operation require verification on test hardware. The process is not forcibly terminated. Nonzero return, missing expected adapter entry point or partial extraction prevents further automatic use; the folder and journal are retained for investigation. On reported success, it inventories all extracted files and records ExtractionResult.json. Exit code 0 means extracted for review, not approved for installation; 2 means blocked, 3 means failed or uncertain wrapper invocation. No automatic retry or flash is attempted.

After independent review of the extraction output, use firmware-silent-manifest as described below. When automatic extraction journals are present, both must exist and the recorded successful file inventory, pins and adapter must match the manifest. Failed or incomplete extraction cannot proceed. A separate manually extracted and reviewed directory remains supported without extraction journals. The install command still requires the independently approved manifest hash; extraction never grants flash authorization by itself.

Reference: https://www.powershellgallery.com/packages/Lenovo.Client.Update/1.0.6/Content/public%5CGet-LnvDownload.ps1

## Unattended Lenovo BIOS deployment (experimental)

The silent workflow is separate from the interactive installer. On a test system, a deployment administrator must independently review and extract the exact verified Lenovo BIOS package into its own Payload subfolder under the schema 2 download directory. Preserve the vendor's filenames and layout. Read the package-specific Lenovo instructions, verify that the exact entry point supports the documented silent and no-reboot behavior, confirm the intended source/target version ordering and all prerequisites, and select the appropriate fixed adapter. Do not use these commands on an unreviewed package.

    LenovoBIOSManager.Cli.exe firmware-silent-manifest C:\BIOS\Package ThinkCentre-Flash-SCCM
    LenovoBIOSManager.Cli.exe firmware-install C:\BIOS\Package APPROVED_MANIFEST_SHA256 --silent

The first command creates Silent.json without overwriting it and prints its SHA-256. Review the manifest and extracted file provenance before distributing that approved hash independently to deployment targets. The second command is noninteractive: no application dialog, UAC elevation attempt, password prompt or fallback to the interactive installer. It requires an already elevated administrator or SYSTEM, a trusted local fixed NTFS directory, a matching approved manifest hash, the original pinned signed vendor wrapper and identical extracted file hashes. Only the exact approved model family, machine type, source BIOS and catalog package can run. Password-protected BIOS, encrypted OS volumes, changed catalogs and incomplete diagnostics are blocked. No BitLocker changes or credentials are included. The separate extraction command below supports explicitly reviewed extract-only wrappers.

Supported adapter names are ThinkPad-WINUPTP, ThinkPad-WINUPTP64, ThinkCentre-Flash-SCCM, ThinkCentre-Flash64-SCCM, ThinkStation-Flash-SCCM, and ThinkStation-Flashx64-SCCM, **only where the individual package instructions confirm the exact executable/script and flags**. ThinkPad uses -s; supported desktop scripts use /quiet /sccm. The original reviewed scripts are run by system cmd.exe with fixed arguments; no arbitrary command or user-supplied switches. ThinkPad version ordering is reviewed in advance through the pinned exact source/target manifest; ambiguous comparisons do not themselves establish upgrade eligibility. The program will not knowingly invoke same-version, recognized downgrade or different-family updates. It does not bypass Lenovo's own checks or use forced switches.

The application records InstallerIntent.json before starting, waits for the vendor entry process without killing it, and records InstallerResult.json on return. It never requests a reboot itself. An unexpected vendor implementation can still display UI or restart despite selected switches, which is why exact package-specific pilot validation is mandatory. Do not run other BIOS utilities concurrently. The result is not a verified flash outcome.

Exit code 2: blocked before launch. 3: vendor exit or launch outcome requires review (raw vendor code retained where available). 3010: documented WINUPTP silent success, reboot and verify according to deployment policy. Desktop return-code semantics are intentionally not inferred until the exact package is validated. No automatic retry after launch. The same directory cannot be reused after intent creation; investigate the result. Tests are simulated; actual unattended Lenovo updates must be validated on representative hardware before production rollout.

Reference: https://docs.lenovocdrt.com/ref/bios/bios_guide/

## Post-restart BIOS verification (silent)

    LenovoBIOSManager.Cli.exe firmware-verify C:\BIOS\Package APPROVED_MANIFEST_SHA256 --silent

Run after a deployment-managed Windows restart, already elevated or as SYSTEM. No application UI, network lookup, firmware write, vendor process, automatic reboot or retry. Requires trusted Review.json, the independently pinned Silent.json and a schema 2 device-bound InstallerIntent.json created before silent launch. InstallerResult.json is checked if present; it may be absent if the vendor restarted before returning. Older schema 1 journals are not sufficient.

The journal binds machine type, original BIOS version, Windows last boot time and the SHA-256 fingerprint of the SMBIOS UUID (no raw UUID saved). Verification requires the same device and a later boot after launch intent. Exact versions or matching unambiguous complete Lenovo image codes are accepted; no numerical version guesses. Target observation does not prove update causality or successful update of all firmware components. Privileged journal tampering, duplicated SMBIOS UUIDs and unreliable clocks remain limitations.

Exit codes: 0 target version observed after reboot; 2 blocked or inconsistent evidence; 3 no later boot observed; 4 target version not confirmed after a later boot. Each evaluated report is written to a new Verification-*.json without overwriting earlier evidence. No scheduled task registration. Call from the existing deployment workflow. CI uses simulated boot observations, not hardware flash tests.

## Firmware preflight diagnostics (read only)

Preflight runs with Check BIOS update on a complete catalog. For standalone observations choose Advanced / Preflight only, or use:

    LenovoBIOSManager.Cli.exe firmware-preflight

The report checks local Lenovo identity, AC and battery information from GetSystemPowerStatus, system-volume BitLocker protection and conversion state, selected CBS / Windows Update / pending-file-rename indicators, and UEFI and Windows one-time boot state. Administrator rights may be necessary for complete observations. For identified ThinkPad systems, the preflight uses the 25% low-battery warning threshold documented for WINUPTP in Lenovo's BIOS/UEFI Deployment Guide (https://docs.lenovocdrt.com/ref/bios/bios_guide/). This is not a universal or sufficient condition for flashing. AC power is required. Low/critical battery flags block preflight. Other battery-powered models require the specific package instructions rather than a guessed percentage. Devices reporting no battery require AC power. Stricter vendor requirements always take precedence; no battery warning override is used. The reboot indicators are not exhaustive. Encrypted volumes with protection off are not treated as decrypted. No recovery keys are retrieved and no protector is suspended, no power settings or firmware variables are changed. The report always includes outstanding vendor prerequisites; it cannot authorize or trigger a flash. Tests cover simulated decision policy. Actual hardware readings require verification.

## Local firmware signature inspection

Choose Advanced / Verify local EXE in Smart BIOS Update, or use:

    LenovoBIOSManager.Cli.exe firmware-inspect C:\Downloads\bios.exe [EXPECTED_SHA256]

The optional digest must come from an independently trusted source. The inspection holds a read-only file handle, computes SHA-256, checks the optional pin, calls WinVerifyTrust with revocation checking requested and obtains the actual selected signer from the trust state. Certificate checks may use network access. The file is hashed again afterward. Local EXE files up to 2 GiB only. No package is executed or trust policy changed. A trusted signature is not proof of Lenovo publisher identity or exact model compatibility: independently verify both and review release notes before any firmware update. Missing signer identity or a nonzero trust result never produces TrustedSignature. Native CI checks unsigned-file rejection, hash mismatch and unchanged file content. A real signed Lenovo package and hardware still need validation.

Reference: https://learn.microsoft.com/windows/win32/api/wintrust/nf-wintrust-winverifytrust

## UEFI Boot Manager (restricted one-time boot pilot)

Open Boot Manager in the GUI or run the elevated CLI:

    LenovoBIOSManager.Cli.exe boot-list

The inventory reads UEFI BootOrder, BootCurrent, BootNext, SecureBoot and SetupMode using Windows firmware APIs. It temporarily enables the existing SeSystemEnvironmentPrivilege in the process token and restores the prior state. It does not change local policy or elevate itself. It reads only Boot#### identifiers referenced by the three boot variables; unreferenced or dynamically generated boot options may not be shown. Device-path markers (IPv4, IPv6, URI, USB, partition etc.) are hints, not proof of PXE/iPXE/HTTP support, installed media or successful boot. EFI optional data and URI contents are not exported. Legacy BIOS, missing privileges and unreadable firmware variables are reported explicitly; exit code 2 indicates incomplete or unavailable inventory. The inventory itself never changes firmware. The separate one-time boot pilot can set or delete only the standard BootNext variable (NV|BS|RT) after explicit confirmation. It never creates Boot#### entries or writes BootOrder. Use only on a non-production device until physical validation.

    LenovoBIOSManager.Cli.exe boot-next Boot0001 --confirm
    LenovoBIOSManager.Cli.exe boot-next Boot0001 --confirm --recovery-ready
    LenovoBIOSManager.Cli.exe boot-cancel Boot0001 --confirm

Replace Boot0001 with an actual eligible existing active, visible BootOrder entry from boot-list. The GUI provides matching schedule/cancel operations. Scheduling refuses an existing pending BootNext, incomplete inventory, unknown firmware security state, Setup Mode, unsupported path markers, and unknown BitLocker protection state. If system-volume BitLocker protection is on, explicitly acknowledge availability of its recovery key; no keys are read or stored, and protection is never suspended by this tool. Cancellation requires the expected current BootNext and ordinary variable attributes. It may cancel another administrator's scheduled task, so verify ownership first.

A JSON diagnostic snapshot is written before mutation. It is not a raw firmware backup or an automatic rollback. Immediately before mutation the tool rechecks BootNext, BootOrder, and the target variable; afterward it verifies BootNext and BootOrder by readback. The Windows API does not provide atomic compare-and-swap; the mutex coordinates this application only, not Windows or other firmware utilities. Do not run other boot-management tools concurrently. Failed or ambiguous operations are not retried. The GUI disables writes after an uncertain result. Boot success is not guaranteed even when the firmware variable readback succeeds. No BCD changes, WIM staging or automatic restart are implemented.

References: https://uefi.org/specs/UEFI/2.11/03_Boot_Manager.html and https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getfirmwareenvironmentvariableexw

## WinPE provisioning diagnostics (separate CLI)

The build includes out\CLI\WinPE\LenovoBIOSManager.WinPE.exe, an experimental AMD64 console tool targeting the .NET Framework 4.5 API surface. It is separate from the desktop .NET 10 executable. Install the matching ADK optional components WinPE-WMI and then WinPE-NetFX, including matching language resources where required. Copy the WinPE output directory into the image and run after wpeinit. No PowerShell or WPF is required by this diagnostic executable.

    LenovoBIOSManager.WinPE.exe scan --silent
    LenovoBIOSManager.WinPE.exe sdbm-status --silent

Both commands use only local registry/CIM/WMI observations and emit JSON on standard output without prompts, shell commands, network access or firmware writes. scan returns 0 for a complete basic Lenovo WinPE inventory, otherwise 2. sdbm-status returns 0 only when the WinPE indicator, Lenovo identity, zero password state and exact CurrentSetting=Enable are observed with no diagnostic warnings; otherwise 2. A present API class does not establish write support. The SDBM status class was introduced on 2023 models; missing class is reported as NotExposed, not proof that the model lacks SDBM. On supported models Lenovo documents activating System Deployment Boot Mode via F12 followed by Delete and booting external media. Ordinary PXE/WinPE boot does not activate it. Initial SVP provisioning is available as a separate restricted pilot below. Existing password change, TPM actions, other security setting changes and automatic reboot are not implemented in the WinPE module. CI runs --help and simulated --self-test on full Windows; actual ADK WinPE runtime compatibility and WMI availability require testing in a booted image.

References:
- https://docs.lenovocdrt.com/ref/bios/sdbm/
- https://learn.microsoft.com/windows-hardware/manufacture/desktop/winpe-add-packages--optional-components-reference

## Initial supervisor password in SDBM (WinPE silent pilot)

    LenovoBIOSManager.WinPE.exe svp-plan EXACT_MODEL EXACT_BIOS --silent
    LenovoBIOSManager.WinPE.exe svp-initialize EXACT_MODEL EXACT_BIOS --stdin --silent

The first command inspects WinPE, administrator/SYSTEM context, exact Win32_ComputerSystem.Model and SMBIOSBIOSVersion, Lenovo identity, active SDBM, PasswordState=0 and the exact one-string-parameter SetBiosPassword and SaveBiosSettings WMI methods. The second repeats these checks, accepts one bounded password line from a trusted redirected stdin producer (which must close the stream), and rechecks state before invoking the documented Lenovo first-password sequence. Do not put passwords into shell arguments, scripts, environment variables, public PXE/TFTP/HTTP resources or WinPE images. Supply the credential through an independently secured deployment mechanism; no secret broker is included. Store the correct new SVP securely before invoking. The pilot accepts 5-12 ASCII alphanumeric characters as a restricted input format, not a universal Lenovo policy; use a strong unique password and obey the existing firmware policy. No BIOS password policy is changed.

A per-WinPE-session marker in the Windows system directory contains no secret and prevents ordinary repeat attempts. The shared mutex coordinates this application, not external firmware tools. A failed Set stops before Save. No retry, fallback, password recovery, existing password change, TPM or Secure Boot change, or automatic restart. Raw WMI responses and exception details are suppressed; the supplied secret is not deliberately written to disk or logs. Managed strings and WMI/native buffers can temporarily contain cleartext. This is not protection against a privileged observer. The marker can disappear on reboot of a RAM image, so the external deployment workflow must also retain attempt state. Exit code 0 for a successful plan, 2 blocked before write, 3 uncertain or failed firmware outcome, 3010 Set/Save acknowledged and password-state readback 0 or 2; actual password effectiveness is not independently verified. Verify the password at BIOS setup after restart. Test only on isolated hardware. CI exercises simulated invocation order and secret input parsing, not physical password changes.

Reference: https://docs.lenovocdrt.com/ref/bios/sdbm/

## Inject the WinPE CLI into a separate boot.wim (experimental)

    LenovoBIOSManager.Cli.exe winpe-inject C:\Media\sources\boot.wim SOURCE_SHA256 C:\Tools\LenovoBIOSManager.WinPE.exe TOOL_SHA256 C:\TrustedWorkspace --silent

Run already elevated on an AMD64 Windows technician PC. Source and tool must be independently approved; the command verifies both SHA-256 pins and holds read-only handles. It requires an existing trusted local fixed NTFS parent and sufficient space (three source WIM sizes plus a 4 GiB conservative reserve). The tool creates a private workspace, copies the original WIM, automatically selects the explicitly bootable AMD64 WindowsPE index, and uses system DISM to mount only that copy with integrity checking. Without --adk, existing neutral AMD64 WinPE-WMI and WinPE-NetFX packages must be reported Installed by DISM in English. To install missing optional components and their language resources automatically, add --adk auto before --silent (or supply the local ADK installation root).

Only LenovoBIOSManager.WinPE.exe is copied into the new image directory \LenovoBIOSManager. Existing files are never overwritten. No startnet.cmd, winpeshl.ini, registry, firmware, credential or startup behavior is changed. Run the CLI explicitly from your existing WinPE workflow. The method commits the copy, inspects metadata and reopens read-only to verify the embedded executable hash and required package state. It publishes boot.wim and Injection.json only after successful checks; never modifies the original WIM. A partial workspace is retained on error. Only the private mount path is discarded on failure; global DISM cleanup is not invoked. Inspect DISM.log and Injection.log if mount state is uncertain. Exit code 0 means injected for review, 2 preflight blocked, 3 incomplete. No boot is attempted; the image needs independent provenance, ADK compatibility and boot testing. CI checks pure package parsing and image layout policy; actual WinPE servicing and boot must be tested with a real approved ADK image. Host DISM must support the source image version.

## Install required WinPE components from ADK during injection

    LenovoBIOSManager.Cli.exe winpe-inject C:\Media\sources\boot.wim SOURCE_SHA256 C:\Tools\LenovoBIOSManager.WinPE.exe TOOL_SHA256 C:\TrustedWorkspace --adk auto --silent

The optional --adk auto mode uses the standard installed Windows Kits\10\Assessment and Deployment Kit directory under Program Files (x86). An alternate approved local installation root can be specified. Install both the Windows ADK Deployment Tools and Windows PE add-on from Microsoft first. The tool uses the matching installed AMD64 DISM, not a downloaded executable. The technician is responsible for ADK provenance; ACL checks do not authenticate vendor binaries.

After mounting the private WIM copy, the tool reads English DISM image version, installed languages and package states. It requires the same major/minor/build for WinPE components; a language satellite must match its neutral component's full package version. A servicing revision on the base image may differ. Missing neutral/language CAB files are resolved from WinPE_OCs using the fixed Microsoft filenames. WMI and its language resources precede NetFX and its resources. Each CAB is inspected with /Get-PackageInfo and must be applicable before /Add-Package; installed state and exact version are checked after each addition. Existing pending/ambiguous/incompatible packages are rejected. No arbitrary CAB arguments, forced applicability, host servicing or automatic ADK download. Reopen verification checks required installed components and languages. The manifest records added component paths. On failure the private copy is discarded or retained for diagnosis; the source WIM is never serviced. Actual DISM output and ADK servicing behavior still need testing with approved WinPE images, including multilingual cases.

Reference: https://learn.microsoft.com/windows-hardware/manufacture/desktop/winpe-add-packages--optional-components-reference

## WinPE ISO Builder (experimental)

    LenovoBIOSManager.Cli.exe winpe-iso C:\TrustedWorkspace\PE-GUID WIM_SHA256 C:\TrustedWorkspace auto --silent

Use the successful injection output directory and an independently approved SHA-256 of its boot.wim. Already elevated AMD64 Windows, a trusted local fixed NTFS workspace, installed Windows ADK Deployment Tools and Windows PE add-on are required. The last argument selects the standard ADK installation or an explicit trusted local ADK root. Use an ADK compatible with the prepared WIM; the builder does not establish boot loader/WIM version compatibility. It copies the stock AMD64 ADK Media template and substitutes only sources\boot.wim in a fresh workspace. The entire media tree is bounded, hashed and checked for reparse points. It neither edits the source WIM nor injects credentials or startup commands. Use a clean independently reviewed ADK and WIM; hashing alone does not establish that the source contains no secrets.

Oscdimg builds a UDF 1.02 ISO using the stock ADK etfsboot.com and efisys.bin BIOS and UEFI boot images. The builder checks the El Torito catalog checksum, boot entry platforms and image bounds, then temporarily attaches the ISO read-only and compares all visible files against the staged media inventory, including the pinned boot.wim, SDI and boot loaders. It verifies WIM boot metadata, records ISO SHA-256 and file inventory in ISO.json, and returns 0 for BuiltForReview, 2 for Blocked, or 3 for Incomplete. Failure retains the private workspace for diagnosis. The pilot caps media at 4 GiB. No UAC prompt, application UI, boot attempt or firmware change. No automatic FOG upload. The optional Windows UEFI CA 2023 /bootex workflow is described below; stock ADK media is not guaranteed to boot on systems enforcing newer Secure Boot trust or revocation policy. Verify signing and boot compatibility separately. CI exercises synthetic catalog parsing, not real ADK media creation or boot testing.

References:
- https://learn.microsoft.com/windows-hardware/manufacture/desktop/oscdimg-command-line-options
- https://learn.microsoft.com/windows-hardware/manufacture/desktop/winpe-create-usb-bootable-drive

### Graphical WinPE ISO Builder

Open WinPE / WIM, then WinPE ISO Builder. Select the trusted local output parent, installed ADK root (auto by default) and optional Windows UEFI CA 2023 profile. Prepare WIM accepts the source WIM, the separate WinPE CLI (automatically located in the standard release layout if present), and independently approved SHA-256 values for both. Use standard ADK boot.wim selects the standard en-us AMD64 ADK source when present; other languages/images can be browsed explicitly.

Prepare WIM installs missing matching components using the selected ADK and fills the Create ISO tab only from a successfully verified injection result. Prepare WIM + ISO runs both stages in sequence; a failed injection never invokes ISO creation. Create ISO can also use an independently reviewed existing injection folder and approved WIM digest. Original source and tool changes clear their expected digest fields. Changing the prepared folder clears the approved WIM digest. The GUI runs the existing backends on a worker thread, displays an indeterminate stage indicator and JSON report, and prevents normal window closure during servicing. No automatic elevation, reboot or firmware write. Use a trusted administrator-controlled NTFS parent; ordinary user-owned directories can be rejected by existing ACL policy. The CLI interfaces and silent behavior are unchanged. Compilation checks the WPF wiring; real GUI scaling, ADK servicing and physical boot still require validation.

## Windows UEFI CA 2023 WinPE ISO (experimental)

    LenovoBIOSManager.Cli.exe winpe-iso C:\TrustedWorkspace\PE-GUID WIM_SHA256 C:\TrustedWorkspace auto --bootex --silent

This mode uses the Microsoft-documented ADK CopyPE and MakeWinPEMedia /ISO /F ... /bootex workflow (introduced with ADK 10.1.26100.2454). It requires the installed trusted ADK batch tools and simple local paths without shell expansion characters. CopyPE creates a separate private working directory; only its stock boot.wim is replaced with the independently pinned prepared image. The application uses the vendor Deployment Tools environment script, fixed commands and closed stdin. It does not use /UFD, change any disk partition, modify Secure Boot keys or fall back to the 2011 media path. A missing /bootex option or failed vendor command stops the build. The /F flag applies only to the newly created private ISO output path.

MakeWinPEMedia may substitute its own EFI loaders. The resulting ISO is structurally checked for BIOS/UEFI boot entries and read back; all non-loader files, including boot.wim and boot.sdi, must match the approved staged media. Only the named EFI loader paths may differ. Actual output hashes are recorded in ISO.json with the requested boot profile. This mode does not independently establish the CA chain of every embedded boot loader or hardware Secure Boot acceptance. Test the exact ADK version, revocation state and firmware trust on representative devices. A real /bootex build and boot have not yet been exercised in CI; command construction and path policy are simulated.

Reference: https://learn.microsoft.com/windows-hardware/manufacture/desktop/makewinpemedia-command-line-options

## WinPE / WIM Boot Manager: offline preparation

Run the GUI's WinPE / WIM section, or use:

    LenovoBIOSManager.Cli.exe wim-inspect C:\Images\boot.wim
    LenovoBIOSManager.Cli.exe wim-prepare C:\Images\boot.wim C:\Images\boot.sdi C:\Staging --backup-bcd
    LenovoBIOSManager.Cli.exe wim-prepare-media E:\ C:\Staging --backup-bcd

Create the existing local fixed NTFS staging parent first. Use an administrator-controlled location, with trusted media and restricted access. The media command expects an already mounted ISO or extracted Windows media directory with sources\boot.wim and boot\boot.sdi. For a local ISO file use the separate ISO commands below. A readable SMB path can also be used as the source pair. The program does not copy or run scripts outside the WIM. Direct downloads are supported through the pinned HTTP/HTTPS CLI.

WIMGAPI reads the WIM header and XML in query-only mode. Preparation requires an explicitly bootable, single-part AMD64 WindowsPE image, matching metadata, WIM size up to 8 GiB and a recognizable SDI header. Missing installation-type metadata is rejected instead of guessed. This is not cryptographic authentication, malware scanning, full WIM integrity checking or a successful boot test. Only use approved WinPE files. For a real RAM-disk boot the device also needs sufficient RAM and a boot-readable volume; preparation itself does not check BitLocker or change encryption.

Files are copied to a unique staging directory, hashed with SHA-256 and reread to verify the copies. BCDEdit creates a separate Offline.bcd with unique RAM disk and loader identifiers. All modification commands explicitly name that offline store. The optional /export reads the current system BCD into a separate backup file. A successful manifest and BCDEdit log document the result. The shared offline builder additionally reads back the complete store and checks the unique loader/RAM disk GUIDs, boot manager GUID and image filenames. These are configuration checks, not a real boot test. Partial outputs remain on failure; do not treat them as completed. No command in this module changes the active BCD, Secure Boot, BitLocker or UEFI variables; no boot is scheduled and no reboot is performed. Live scheduling and cancellation are a separate experimental CLI pilot described below.

Microsoft references: https://learn.microsoft.com/windows-hardware/manufacture/desktop/wim/dd834971(v=msdn.10) and https://learn.microsoft.com/windows/deployment/configure-a-pxe-server-to-load-windows-pe

## FOG / network WinPE download (CLI)

    LenovoBIOSManager.Cli.exe wim-download https://fog.example/boot.wim WIM_SHA256 https://fog.example/boot.sdi SDI_SHA256 C:\Staging --backup-bcd

Provide both independently trusted 64-digit SHA-256 values and actual static file URLs. HTTP requires --allow-http; HTTPS uses normal Windows certificate validation. No proxy, credentials, cookies, redirects or URL query tokens. Requires HTTP 200 and Content-Length, with size caps of 8 GiB WIM and 128 MiB SDI. Progress is written to stderr; Ctrl+C cancels download before offline preparation. Final staged files are checked against the pins again. Allow space for two copies and reserve. The tool removes only its own cache files, reports cleanup errors, and does not schedule or reboot. Only trusted administrator-controlled staging paths should be used.

## ISO Manager (read-only temporary attachment)

Select **Inspect ISO...** or **Prepare ISO...** in the WinPE window, or use:

    LenovoBIOSManager.Cli.exe iso-inspect C:\Images\WinPE.iso
    LenovoBIOSManager.Cli.exe iso-prepare C:\Images\WinPE.iso C:\Staging --backup-bcd

The module opens a local fixed-drive ISO with Windows Virtual Disk API and attaches it read-only, without permanent lifetime. It matches the returned optical device with exactly one drive letter via QueryDosDevice; it never guesses by the newest drive or changes letter assignments. The program releases only its own handle on completion/failure and never calls DetachVirtualDisk on an existing image. Already mounted images or systems without a unique assigned optical letter can use Browse mounted ISO / extracted media instead. No PowerShell is needed at runtime. Mounting is not executing media. Only approved ISO files should be selected; the source is not authenticated. Preparation copies only the required WIM/SDI through the existing offline pipeline, not the entire installation media. Neither inspection nor preparation schedules a boot.

References: https://learn.microsoft.com/windows/win32/api/virtdisk/nf-virtdisk-openvirtualdisk and https://learn.microsoft.com/windows/win32/api/virtdisk/ne-virtdisk-attach_virtual_disk_flag

## WinPE readiness check (read only)

After successful offline preparation, use **Check prepared folder** in the GUI or:

    LenovoBIOSManager.Cli.exe wim-preflight C:\Staging\WinPE-...

The checker validates the expected manifest fields, fixed local NTFS staging path, file presence, SHA-256 against the local preparation manifest, WIM boot metadata and SDI header. It reads the isolated BCD boot manager and the system BCD boot manager through the documented BCD WMI provider, checking for existing or persistent BootSequence and a valid default entry. It also checks for pending UEFI BootNext, the current Secure Boot/Setup Mode state, both protection and conversion status on the staging and OS volumes, and usable physical RAM. The conservative RAM heuristic is the greater of 4 GiB or WIM+SDI+2 GiB; this is a project policy, not a Microsoft boot requirement.

The check requires administrator rights. Encrypted, partially encrypted, suspended or unknown volume states are not considered ready; it never changes BitLocker. The SHA-256 manifest is unsigned and cannot prove provenance or protect against replacement of the entire staging directory. Only use administrator-controlled staging folders and trusted images. A passing result is preliminary, not verification of all BCD device elements, ACL security, Secure Boot compatibility or bootability. The readiness checker itself does not modify active BCD, UEFI variables, volumes or files.

References: https://learn.microsoft.com/en-us/previous-versions/windows/desktop/bcd/enumerateelements-bcdobject and https://learn.microsoft.com/en-us/windows/win32/secprov/getconversionstatus-win32-encryptablevolume

## Live WinPE one-time boot — experimental GUI and CLI pilot

The WinPE / WIM window now includes **Live Boot...**. It remembers the most recently prepared folder for the current session and can also open a previously prepared folder. The separate live window shows current Windows BootSequence, runs read-only preflight, requires source/staging acknowledgment before scheduling, and refreshes status after an operation. Cancellation is available only for a sole pending loader with the exact application description and path read through BCD WMI. The GUI copies the full report, including the operation's journal location, and blocks further changes in that window after an uncertain result. Use Refresh to inspect state after reopening the application; no result is inferred from local session history.

    LenovoBIOSManager.Cli.exe wim-status

Status is read-only. No scheduled task, persistent sequence, foreign loader or multi-entry sequence is silently removed.

On an isolated test computer only, after a successful preparation and preflight:

    LenovoBIOSManager.Cli.exe wim-schedule C:\Staging\WinPE-... --confirm

The explicit confirmation authorizes preparing a trusted WinPE for the next restart. The command does not restart the computer. It requires a fixed NTFS staging tree, a fully decrypted OS and staging volume, a valid UEFI/BCD state, sufficient RAM and files matching the manifest. It also rejects staging trees and image files with untrusted owners or applicable write/delete/ACL allow permissions. Only SYSTEM, Administrators and TrustedInstaller are considered trusted by this conservative ACL policy. Some otherwise valid locations will be rejected, including typical user-owned Documents folders. It does not grant permissions or change BitLocker or Secure Boot. The administrator must use a properly secured location and independently verify image provenance. ACL checks cannot exclude all concurrent privileged changes.

The command exports the current system BCD to a unique journal directory under the staging folder, then creates fresh private GUIDs for the loader and RAM disk objects. It uses the same parameter layout as offline preparation, rechecks UEFI BootNext and BCD BootSequence, and sets a one-time sequence using BCDEdit /bootsequence. It never writes permanent display order, default, timeout, firmware BootOrder or BootNext. It rereads the manager using WMI to verify the sequence and unchanged permanent state. The shared mutex coordinates this program only; external boot utilities must not be used concurrently. A failed operation may leave unused private BCD objects; it never automatically imports the BCD backup.

Cancel before reboot using the exact loader GUID from the schedule result:

    LenovoBIOSManager.Cli.exe wim-cancel {loader-guid} --confirm

Cancellation refuses a default/permanent entry, any multi-entry or persistent boot sequence, and entries without the exact application marker and application path read through the typed BCD WMI provider. It exports a backup and removes only the matching pending sequence. It deliberately retains loader/RAM disk objects and image files, including after successful boot; cleanup of newly marked private pairs is available as a separate experimental CLI operation described below. Actual boot remains untested; a successful sequence assignment is not proof of Secure Boot compatibility. Live operations are not invoked in CI.

Microsoft reference: https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/bcdedit--bootsequence

## Private WinPE BCD cleanup (experimental)

    LenovoBIOSManager.Cli.exe wim-cleanup-plan C:\Staging\WinPE-...\LiveBoot-...
    LenovoBIOSManager.Cli.exe wim-cleanup C:\Staging\WinPE-...\LiveBoot-... --confirm

The plan reads a trusted operation journal, inventories BCD objects and element references through WMI, and verifies that the private loader and RAM disk have exact unique markers and no incoming references from other objects. The read-only plan writes diagnostic logs but does not modify the BCD. Cleanup requires administrator rights, no pending UEFI or Windows one-time boot, a known non-target current Windows loader, an unchanged boot menu and a complete reference graph. It exports the BCD before mutation and deletes the exact loader and RAM disk in that order using /nocleanup (no automatic removal of other references). It rereads the graph between deletions and afterward. A failed or ambiguous operation stops, retains remaining objects, and never imports a backup automatically. External privileged BCD writers cannot be excluded atomically; do not run other boot management software concurrently.

Only schema 2 operation journals with unique per-object markers are eligible. Older journals, partial pairs and unrecognized BCD element/device formats are deliberately blocked. The initial graph checker is conservative and may reject otherwise valid configurations. No automatic startup cleanup or image/file deletion is implemented. Native CI exercises this operation on a disposable offline BCD, not on the system BCD. Use the live command only on a test computer.

## Native Windows integration checks

CI runs tests/Run-WindowsIntegration.ps1 after the simulated tests and CLI build. It uses DISM to capture a tiny disposable data-only WIM, verifies the native WIMGAPI metadata and original file hash, confirms that a nonbootable WIM is blocked, and exercises the same offline BCD builder with disposable input paths. The SDI is deliberately synthetic, so this test cannot represent a working WinPE boot. All BCDEdit mutations target the newly created offline store. CI checks that an existing offline store is not overwritten, reads its boot manager through the BCD WMI provider and tests the live-style sequence commands against that disposable offline store only. It also generates a disposable data ISO with IMAPI2, mounts it read-only through the ISO module, checks discovery of WIM/SDI and rejects its intentionally nonbootable WIM. No ISO or WIM in this test is a working WinPE. It removes only the integration fixture directory. Run the test locally only on an elevated disposable Windows VM. No boot or firmware write is attempted.

## Read-only comparison and compliance

Use Compare in the GUI to compare the current in-memory inventory with a previously exported JSON snapshot. Rescan before comparing to obtain current firmware observations. CLI `compare` compares two files offline; `verify` reads the current machine. Changed, missing, extra, and ambiguous exact-case setting names are reported. Cross-model comparisons are informational only; firmware version differences, duplicate setting names, or WMI warnings prevent a compliant result. The comparison does not establish security compliance or password equivalence, and does not stage or apply any settings. CLI returns 0 for an exact comparable match, 2 for differences/incomplete comparison, 3 on invalid input. Reports can be exported to JSON.

## Smart BIOS Profiles (preview and restricted batch pilot)

The Profiles window captures selected Wake-on-LAN / AC-recovery settings from the last scan into a versioned JSON baseline, or checks an imported profile against a fresh inventory. CLI:

    LenovoBIOSManager.Cli.exe profile-capture BIOS.json Classroom.json Classroom WakeOnLAN
    LenovoBIOSManager.Cli.exe profile-plan Classroom.json

Profile capture requires a complete Lenovo inventory and exact names; output files are created without overwriting existing files. Plans distinguish matched, missing, ambiguous, unsupported, blocked and individual pilot candidate entries. A changed model or BIOS version requires review for differing values, and exact values are not treated as proof of cross-model functional equivalence. Candidates must pass the existing password-free pilot policy and actual firmware-reported selections; no guessed name or value aliases. Profiles intentionally exclude all non-pilot settings and do not store credentials. A profile alone never authorizes writes. Exit code 0 for profile-plan means every selected value matches the observed inventory; code 2 means review is needed. The experimental batch pilot is available on an isolated test computer only. In the GUI use Load and check profile, review the complete plan, then Apply checked profile. CLI:

    LenovoBIOSManager.Cli.exe profile-plan Classroom.json > ApprovedPlan.json
    LenovoBIOSManager.Cli.exe profile-apply Classroom.json ApprovedPlan.json --confirm

A plan with differences normally returns exit code 2; inspect its JSON before explicitly authorizing application. Use CMD or UTF-8 output encoding. The plan is unsigned, identifies the observed model, firmware and values (not a unique device identity), and must be reviewed on the actual target. All rows must be matched or eligible, same model and firmware, password-free for writes, and no overlapping parameter alias groups. The engine recomputes the plan under the existing BIOS write mutex, writes a flushed JSON snapshot and intent, then scans and checks everything again before staging. It calls Save once after all stage acknowledgments, in line with Lenovo's WMI guidance. On stage failure no Save is called; on an ambiguous result there is no automatic retry or discard. Pending changes from an external firmware tool cannot be ruled out; start from a clean reboot and do not run other BIOS tools concurrently. This is not an atomic transaction or guaranteed rollback. Restart manually after acknowledged Save and use profile-plan to verify. The password-free CLI cannot apply protected plans. Remote deployment, automatic reboot and hardware validation are not included. The new tests use simulated providers only.

## Apply a checked profile with an existing SVP (experimental GUI pilot)

On a matching test Lenovo with a supported existing supervisor password, Load and check profile automatically previews the protected path. The plan declares AuthorizationMode=ExistingSVP and the GUI shows a masked password field. Enter the existing SVP once and explicitly confirm the whole plan. The normal password-free CLI application refuses a protected plan; the following CLI command only previews it:

    LenovoBIOSManager.Cli.exe profile-plan-svp Classroom.json

Protected application shares the ordinary batch engine, exact-model and BIOS checks, alias-group protection, full pre-write inventory backup and revalidation. It also requires the same password state, machine family and authentication interface seen during preview, and validates the WMI method schemas before staging. With Opcode, all settings are staged, the existing SVP is supplied once, and one Save follows; in Legacy mode the existing SVP is included in each stage and in one Save. This follows the vendor's single-save guidance. Failure at any stage or authorization stops before Save, and failed or ambiguous writes are never retried or automatically discarded. This is not an atomic transaction. No password is placed in the plan, command line, backup or result journal; provider buffers and process memory can temporarily contain cleartext. No new setting categories or password types are enabled. Actual firmware testing is required.

## Optional controlled write pilot

Only on a non-production test device. Ensure no other BIOS utility is running and no firmware changes are pending. Record baseline and recovery information. Open the GUI as Administrator; select a pilot setting and read choices, then select a desired value and explicitly confirm. Alternatively, use an elevated CMD:

    LenovoBIOSManager.Cli.exe apply WakeOnLAN Disable Enable --confirm

Replace exact old/new values with those actually observed. Writes are limited to a short case-sensitive allow-list of Wake-on-LAN and AC recovery names, require PasswordState=0, require Set/Save/GetSelections classes, require an unambiguous exact current value and a firmware-reported desired value. Secure Boot, TPM, storage mode, boot order, BIOS passwords and certificates cannot be modified by this version. The CLI still requires GetBiosSelections; the local GUI has a separately scoped desktop pilot. Unsupported WMI return formats fail closed.

Before writing, the tool rescans and creates a JSON snapshot in %LOCALAPPDATA%\LenovoBIOSManager\Backups. This is an inventory, not a binary BIOS backup and not a guaranteed rollback. It stages one setting and calls save only on a literal successful stage result. It does not automatically discard changes, retry or reboot. A failed or interrupted write may leave pending changes. Inspect firmware and restart manually if appropriate; rescan after restart to verify. The application does not claim that a save is verified before reboot. The GUI allows at most one apply attempt per session. The mutex coordinates this application's concurrent processes only; other vendor tools are not controlled. Do not perform multiple writes without a restart and verification.

The BIOS Settings page requires explicit Scan. Open the value list to request GetBiosSelections, when needed; successful explicit choices are cached only for that inventory and exact setting name. On desktop firmware without that interface, selecting a row displays already-read embedded choices. Apply displays its blocked reason. New inventory clears selection and cached choices. The displayed gate never replaces independent pre-write validation.

### BIOS Password session

Settings → BIOS Password sets a global default or an override for the actual local computer. These candidates are not verified on entry, do not set the firmware password, and are retained only as SecureString values in this process. The UI selects the compatible device override first, otherwise the global default, or prompts for an individual SVP. The user can uncheck the session password before confirming a write. A successful Save using an individual password retains that candidate for the local computer during the session; it does not change the global default. Existing-SVP rotation uses the same input but invalidates the old local credential on an acknowledged or uncertain update. A failed authentication or explicit vendor Access Denied suppresses reuse of the common password on that device and requests an individual candidate, without submitting it. A new explicit attempt requires inspection, any required restart and fresh approval. Firmware may limit password attempts and leave changes staged. No silent retries, password guessing, fallback to other interfaces, registry/INI/JSON/CLI password storage, or remote firmware write support. Closing the application clears both candidates, including any individual candidate entered after a refusal. Temporary managed strings and Windows/WMI buffers cannot be guaranteed to be erased. An actual hardware password and write workflow still require a controlled pilot.

### Local desktop single-setting pilot

The new desktop path is confined to local GUI operations. The exact case-sensitive setting name and current/desired tokens must agree with a complete, unique embedded Optional list and the current value must occur in that list. No new setting names are added to the write allow-list. Only an identified ThinkCentre or ThinkStation without GetBiosSelections, complete inventory and detected Set/Save/PasswordState interfaces can qualify. PasswordState 0 uses Set then Save; PasswordState 2 requires the existing supervisor password and detected opcode interface, then Set, Authenticate, Save as described in Lenovo's WMI BIOS Interface guide (https://docs.lenovocdrt.com/ref/bios/wmi/wmi_guide/). Other masks and missing opcode are blocked. The service uses the same global mutex, binds method schemas before writing, rescans and checks the exact approved raw row including all options, creates a new raw inventory backup, rescans once more, compares inventory, and stops on any failure. No automatic fallback, retry, password storage, or reboot. A successful Save is pending manual restart and verification. This is an experimental single-setting path; a physical desktop test remains required, and a reported option is not proof that firmware accepts the change.

## Active Directory and remote BIOS inventory (read-only pilot)

Open **Computers** in the main window. Connect a domain session or click Refresh AD, or use:

    LenovoBIOSManager.Cli.exe ad-search dc.example.invalid PC- "OU=Clients,DC=example,DC=invalid" --silent
    LenovoBIOSManager.Cli.exe remote-scan pc01.example.invalid --silent
    LenovoBIOSManager.Cli.exe remote-scan pc01 --silent
    LenovoBIOSManager.Cli.exe remote-scan 192.0.2.10 --silent

The directory lookup uses the current Windows credentials, explicit Kerberos on LDAP port 389 with signing and sealing, and no referrals or anonymous/NTLM fallback. Specify the actual DC FQDN and a nonempty literal computer-name prefix; optional base DN must be within the server's default naming context. The explicit CLI ad-search remains bounded to 200 objects. The GUI connection/refresh uses a separate paged AD roster with up to 10,000 observed records, 500 records per LDAP page, at most 100 pages and a best-effort 90-second budget between page requests. Limited, duplicate or ambiguous results are flagged Partial. Disabled accounts, missing FQDNs and inconsistent names cannot be selected from the table for a remote query. Direct computer name, FQDN or IP entry is available without AD search. AD inventory is not a live hardware or availability test.

Remote inventory connects to the requested computer with WMI/DCOM Packet Privacy and explicit Kerberos authority. It reads Windows identity first and requires a domain-joined host name matching the selected FQDN. Only identified Lenovo devices receive fixed read queries in root\wmi. The report contains model, product family, BIOS version, WMI classes, settings and password state; unavailable fields are marked partial. No remote method invocation, BIOS write, process launch, reboot, firewall or service changes; no local fallback. Requires existing authorized WMI/DCOM permissions, DNS/Kerberos and domain firewall configuration. WMI/DCOM timeouts are best effort, not a guaranteed whole-query deadline. Optional session-only domain credentials are available through Domain Session in the GUI; no password is persisted. Separate CLI invocations and local/SYSTEM operations still use their existing Windows identity. Scan operates one target at a time and never automatically scans the discovered list. JSON output can be copied or exported without overwriting existing files. Directory and BIOS reports may contain internal infrastructure details.

Exit codes: 0 complete, 2 unavailable/blocked or non-Lenovo, 3 partial. The CLI is noninteractive. CI tests input and identity policies, but an actual domain and remote Lenovo WMI connection are not yet validated. This is not remote BIOS mutation support.

### Manual remote computer entry

Use the computer field in Computers and click Read BIOS. The same single-target input forms are supported by remote-scan --silent. No AD search is needed. A short name is qualified with the selected domain session, authenticated AD context or Windows USERDNSDOMAIN; if none is known, use the full name. An IPv4 or IPv6 address requires reverse DNS to return a valid computer FQDN and forward DNS to include the requested IP. The report names the actual authenticated FQDN and, when different, the requested input. DNS agreement is a prerequisite, not a guarantee of an immutable address binding: WMI connects by name and independently authenticates the Kerberos HOST principal and reported Windows identity. Incorrect/missing PTR, scope mismatch or failed identity validation blocks inventory. No direct-IP WMI, NTLM fallback, workgroup authentication, subnet/range scanning, remote firmware write or local fallback. Batch/deployment inputs still require their existing explicit FQDN/AD selection policies. Changing the manual target clears old AD selection; typing and selecting never start a read.

### Domain Session (GUI)

Choose Domain Session in Settings or Computers. Enter the AD DNS domain, a short user name, DOMAIN\user or UPN, password and auto or an exact DC FQDN. Connect performs one signed/sealed Kerberos LDAP bind and validates the DC identity and domain. Failure leaves the previous session unchanged. No automatic retry or NTLM fallback. The selected password is retained in SecureString for this GUI process only, with temporary copies for Windows authentication APIs. Windows libraries may retain temporary credential buffers; this is not protection against a compromised process. This feature never writes the password into preferences, JSON, CLI arguments or logs. Use Windows credentials clears the session. The selected DNS domain restricts explicit credential use to exact-domain computer FQDNs. AD discovery, OU navigation, search and remote WMI inventory share the session. Local BIOS, separate CLI processes, reporting tasks, file-server operations and firmware write permissions retain their existing Windows context. LDAP success is not proof of DCOM or Lenovo WMI permissions.

Successful Domain Session connection automatically loads the embedded Computers roster. Click Refresh AD to load with current Windows credentials; opening the application or merely switching tabs does not query the directory. Confirming an OU or DC reloads that directory scope. The OU tree starts collapsed; explicit expansion retrieves children. A single explicit Read BIOS command handles one or multiple selected devices. Selecting a row or typing a filter never reads firmware. Fleet and directory scope controls are grouped under collapsed sections.

### AD roster and access filters

The GUI lists AD accounts, including disabled and unknown-status accounts. Search locally by name, DNS name, OS or DN/OU; filter by OS, account state and observed access status. The first 50-record page is checked automatically after the list loads; explicit page navigation checks only previously unchecked eligible records. Disable Auto-check page to opt out, or use Check status to refresh the current page. Up to seven concurrent read-only WMI access observations (one slot reserved for an explicit priority BIOS read) use a snapshot of the chosen domain credentials and explicit Kerberos. Stop check cancels queued targets; active synchronous calls must return. Disabled accounts, ambiguous identities and out-of-domain targets are not checked. An Online observation means Windows identity matched and the Lenovo root\wmi namespace opened, not that every BIOS property is readable. No access is an explicit authorization/logon refusal; No response is not proof of an offline machine. Authentication issues, unavailable WMI, non-Lenovo, identity mismatches, unknown and not checked are distinct. Results have a check timestamp and are point-in-time observations, not persistent monitoring or a firmware authorization. Refresh AD resets observations. Filtering does not trigger network traffic. Full BIOS settings and password-state inventory still require Read BIOS. Directory report display is summarized; Copy/Export JSON contains the complete loaded directory account list (not access observations). No full-domain WMI sweep, automatic firmware write, authentication downgrade or remote settings change. Native CI uses synthetic roster/access fixtures; actual LDAP paging, domain authentication and WMI behavior need a live-domain pilot.

### Remote WMI access diagnostics

A remote inventory with Unavailable and no Inventory may fail while connecting to root\cimv2 or querying Win32_ComputerSystem, before Lenovo-specific access. Failure messages distinguish the stage and HRESULT. The common E_ACCESSDENIED (0x80070005) and WBEM_E_ACCESS_DENIED (0x80041003) codes are diagnostic hints, not proof of which ACL denied access. Test from the same account and client using wbemtest.exe, the target FQDN, explicit Kerberos authority (Kerberos:HOST/target-fqdn), Packet Privacy and Impersonate. Connect to the target root\cimv2 first; query SELECT Manufacturer,Model FROM Win32_ComputerSystem. If that succeeds and the target is Lenovo, separately test root\wmi and SELECT CurrentSetting FROM Lenovo_BiosSetting. Check approved domain account/delegation, WMI namespace Enable Account and Remote Enable, applicable DCOM security and scoped Domain-profile WMI firewall policy. Do not disable UAC, DCOM hardening or firewall, or grant broad write access. No credentials or authentication policy are changed by the inventory tool.

### Automatic domain discovery and OU browser

    LenovoBIOSManager.Cli.exe ad-discover --silent
    LenovoBIOSManager.Cli.exe ad-ou auto --silent
    LenovoBIOSManager.Cli.exe ad-ou auto "OU=Clients,DC=example,DC=invalid" --silent
    LenovoBIOSManager.Cli.exe ad-search auto PC- --silent

In Remote / AD, Discover domain uses Windows DC Locator (DsGetDcNameW) and validates the selected DC with a signed/sealed Kerberos LDAP bind and RootDSE. It also reads a bounded list of enabled domain-controller computer records, including RODC records. Those names are candidates only, not verified reachable controllers. Selecting a different DC requires a fresh authenticated bind on the next query. Manual FQDN entry works without auto discovery. There is no automatic failover or credential fallback.

Browse OU loads organizational units and ordinary containers one level at a time, including the default Computers container, and returns the selected DN to the search box. It supports escaped commas in DNs, validates immediate parent identity, limits each query to 500 children, and limits the GUI tree to 3,000 nodes and 32 nested levels. Partial results are reported; enter a known DN manually when necessary. No recursive automatic computer scan, directory write, firewall change, or remote firmware operation is performed. The existing literal prefix requirement and 200-computer search limit remain. All CLI commands are noninteractive with exit codes 0 complete, 2 blocked/unavailable, 3 partial. Tests simulate directory identity and DN navigation; actual DC discovery and GUI tree behavior require a live AD test environment.

Reference: https://learn.microsoft.com/windows/win32/api/dsgetdc/nf-dsgetdc-dsgetdcnamew

### Mass BIOS Inventory (read-only)

Select multiple eligible computers in the AD results with Ctrl/Shift and choose Read selected. Review the target list and select 1, 2, 4 or 8 parallel queries (default 4). Start inventory explicitly. Each target uses the existing identity-checked Kerberos WMI reader; a non-Lenovo computer is classified as not applicable, not as a successful BIOS read. The results table shows status, model, BIOS, password state and settings count; select a row for its JSON details. Export JSON writes a new report containing all selected results and counts.

    LenovoBIOSManager.Cli.exe remote-scan-batch C:\Admin\targets.json --parallel 4 --silent

The UTF-8 JSON input is an array of explicit FQDN strings, for example ["pc01.example.invalid","pc02.example.invalid"]. No subnet, wildcard expansion, ping sweep, implicit enumeration or credential fallback. At most 200 targets, deduplicated case-insensitively; max 8 concurrent queries per process. Output is JSON on stdout. Exit 0 all targets evaluated (including non-Lenovo), 2 invalid input, 3 incomplete, 130 queued targets cancelled. Ctrl+C or Cancel queue stops claiming new targets; active synchronous WMI calls finish or return errors under existing best-effort timeouts. There is no guaranteed total time limit and no forced termination. Cancelled targets are retained as NotStarted. Each host's raw settings are bounded to 262,144 characters. No BIOS change, remote process launch, reboot, firewall change, retry or automatic scan of the entire directory. Parallelism and cancellation are simulated in CI; real domain/DCOM access and GUI behavior need validation. Start small before using larger batches.

### BIOS Compliance Manager (offline)

Open Compliance from the Remote / AD window to load an exported Mass Inventory JSON, or open it directly from a completed Mass BIOS Inventory session. Choose Smart Profile for comparison of selected exact settings or Full snapshot for comparison of the entire captured setting list, including extra names. Select an independently reviewed reference. The report groups targets by model and BIOS revision, shows compliant/non-compliant/review/not-applicable counts, and provides per-device observed differences. Filter by status, inspect differences, and export JSON to a new file.

    LenovoBIOSManager.Cli.exe compliance-profile C:\Admin\batch.json C:\Admin\profile.json --silent
    LenovoBIOSManager.Cli.exe compliance-snapshot C:\Admin\batch.json C:\Admin\reference.json --silent

Only complete, valid Lenovo observations with the same model and BIOS revision are comparable. Values and setting names are case-sensitive; missing or ambiguous names require review, not inferred aliases or write eligibility. A non-Lenovo observation is not applicable, never proof of compliance. Protected BIOS can still match observed values. The report retains unavailable and cancelled devices. Exit 0 means all comparable devices match and no unresolved targets remain, 2 invalid input, 3 review required or no comparable devices, 4 confirmed deviations without unresolved targets. The first 256 detailed differences per device are included; counts retain all detected differences. Offline batch input is capped at 128 MiB and 200 targets. Historical observations are not evidence of current BIOS state, and JSON files are not authenticated attestations. No WMI selection queries, network connections, remote commands, profile application or firmware changes. CI validates simulated comparison cases; real UI and domain inventories require validation.

### Fleet BIOS Profile Deployment (experimental, local execution)

    LenovoBIOSManager.Cli.exe fleet-profile-plan C:\Admin\targets.json C:\Admin\profile.json C:\Admin\new-manifest.json --silent
    LenovoBIOSManager.Cli.exe fleet-profile-apply C:\Admin\approved-manifest.json APPROVED_SHA256 C:\TrustedJournals --silent

The planning command accepts up to 200 explicitly selected domain FQDNs, uses four bounded Kerberos WMI workers, reads firmware-reported choices using only GetBiosSelections, and writes a new manifest without overwriting an existing file. It rechecks inventory and device identity before marking a target Ready. Each plan is bound to the target FQDN and a SHA-256 fingerprint of SMBIOS UUID. Duplicate fingerprints within the selected fleet are blocked. Only the existing narrow Wake-on-LAN and AC power recovery allow-list, exact matching model and firmware, complete inventory and password-free BIOS are eligible. No remote firmware write or remote process execution.

Review the manifest and distribute its approved SHA-256 independently through a trusted deployment mechanism. The local apply command can be called by an existing GPO/FOG software deployment workflow. It requires an already elevated administrator or SYSTEM on the intended domain-joined Lenovo. It does not prompt or elevate. It checks the hash, a 24-hour manifest validity window, local FQDN and device fingerprint, then re-reads inventory and selections and requires the same approved plan. The existing guarded ProfileApplyService repeats pre-write checks, records a backup, stages only reviewed settings and calls Save once. A separate local attempt journal is created before invoking the service in a trusted fixed NTFS parent; reuse the same protected journal parent across deployments. An existing attempt marker blocks ordinary replay for that manifest. This is not protection against privileged deletion of journals or other firmware tools. No automatic retry or reboot, no password storage or SVP-protected writes. Exit 0 already matched, 3010 Save acknowledged (verify after reboot), 2 blocked, 3 uncertain or failed. Acknowledgement is not proof of effective BIOS changes. The planner is read-only, but local apply can change firmware settings. The CLI does not deploy GPOs, schedule jobs or invoke commands on remote computers. CI simulates policies and provider responses; live domain and hardware testing are mandatory before production use.

### Additional documented setting names

The current development branch adds the exact WMI names BootUpNumLockStatus (On/Off) and OptionKeysDisplay (Enabled/Disabled) to the existing narrow pilot policy, according to the Lenovo ThinkCentre and ThinkStation Startup references:
https://docs.lenovocdrt.com/ref/bios/settings/thinkcentre/startup/
https://docs.lenovocdrt.com/ref/bios/settings/thinkstation/startup/

Both the documented tokens and the actual device-reported options must agree. There is no name guessing or expansion to boot order, FastBoot, USB boot, Secure Boot, TPM or storage settings. Existing capability, authorization, backup, identity and readback requirements remain. API-backed profiles can include the new names. Embedded desktop single-setting support does not imply embedded-choice fleet deployment. Hardware support and acceptance remain unverified.

### Local batch editing (experimental)

In BIOS Settings select multiple independent supported rows with Ctrl/Shift. The existing Apply button becomes Review (N); selecting rows does not read WMI. Review obtains fresh exact choices for all selected settings, including complete embedded Optional metadata where eligible. The same compact batch window is used locally and remotely. Local authentication uses only the existing local/global SVP session, never remote overrides. The local service takes the existing application-wide firmware mutex, binds all required native method schemas, repeats inventory and choice checks before and after a flushed create-only backup in the existing local backup directory, stages changed rows and saves once. Unchanged rows are skipped. Any refusal or uncertain outcome stops; the GUI blocks further writes in that application session and requires explicit Scan. No automatic retry or reboot. Local non-domain systems are eligible. The existing single-row workflow is preserved. Hardware acceptance is still required.

### Direct remote batch Apply (experimental)

In Computers, Read BIOS, then select one or more eligible rows (Ctrl/Shift) and choose Edit setting. The same window now supports all selected independent setting groups, including validated embedded Optional choices on supported desktops. Every reviewed row must retain a firmware-reported current value or an explicitly selected new value; unchanged rows are not staged. Overlapping aliases are rejected. Review the target and complete change list before Apply. A single device-bound create-only journal records the complete batch. Fresh inventory, choices, identity, boot and method schemas are checked before staging; identity and boot are checked before each native write call. One password-free or existing-SVP session stages the changed settings, authenticates once for Opcode, and calls Save once only if every prior stage is acknowledged. A failed stage may leave pending changes; no automatic retry, rollback, or reboot. The existing one-intent-per-device-boot rule still applies. This is not an atomic transaction. No physical hardware validation is implied.

### Remote single-setting Apply details (also apply to batches)

Read BIOS explicitly in Computers, select one eligible pilot setting (Wake-on-LAN, AC-power recovery, BootUpNumLockStatus or OptionKeysDisplay) on the current target, then choose Edit setting. The dialog reads actual firmware choices and displays the authenticated FQDN, device fingerprint, model and BIOS. The current Windows/domain session must be authorized for WMI, the operator must run elevated, and the remote BIOS must be password-free or expose a supported existing-SVP Opcode/Legacy interface. On identified ThinkCentre/ThinkStation models without GetBiosSelections, the same established desktop policy accepts only complete exact embedded Optional values, with no password or SVP-only Opcode protection. A reported but failed selections API never falls back to metadata. The edit session holds one credential snapshot, validates exact method schemas and checks the device UUID, Windows boot timestamp, entire inventory and choices again before Set and Save. Before any write, it records a create-only local intent and inventory backup under ProgramData\LenovoBIOSManager\RemoteAttempts. On first write, the application attempts to create the missing LenovoBIOSManager and RemoteAttempts directories with protected administrator/SYSTEM ACLs on fixed NTFS. The ProgramData parent must pass the conservative ancestor ownership/delete/ACL checks. Existing untrusted directories, reparse points or conflicting intents block the write; no ACL takeover, alternate journal location or automatic deletion. A prior intent for the device and boot blocks another attempt from the same administrative workstation. This is not a distributed lock: coordinate all other administrators and local/vendor BIOS tools. Use a clean reboot before the first write. For supported SVP-protected devices the global in-memory SVP may be selected or replaced with an individual one for the authenticated FQDN and UUID fingerprint. Local-machine overrides are never used for remote devices. A rejected authorization clears that device override and offers a masked prompt for the next explicit operation, not a retry. No passwords are persisted in files or logs, and the firmware call runs over the existing Kerberos packet-privacy connection. Managed and provider memory may contain transient plaintext. No password guessing, automatic retry, rollback or restart. Acknowledged Save requires separately managed reboot and readback. Physical Lenovo and real domain validation are still required.

### Graphical Fleet Deployment Manager

In Remote / AD, select the intended eligible computers and choose Plan deployment. Load an existing Smart Profile, inspect its reference model, BIOS and setting count, and prepare plans with 1, 2, 4 or 8 parallel read queries. Cancel queue stops new requests and preserves returned plans. The table displays Ready, AlreadyMatched, Blocked or NotStarted and the exact per-device plan rows. Export manifest saves the same format as the CLI and displays its SHA-256 for independent review; existing files are never overwritten. The hash identifies the exported bytes, not an approval or a signature. A failed export may leave a partial file; do not distribute it. The GUI does not execute remote or local BIOS writes, publish GPOs, handle passwords or reboot computers. Use the existing fleet-profile-apply command only in a separately authorized local deployment workflow. CI does not verify live AD/WMI or WPF scaling.

### Fleet deployment with an existing Supervisor Password

    LenovoBIOSManager.Cli.exe fleet-profile-plan targets.json profile.json new-manifest.json --existing-svp --silent
    LenovoBIOSManager.Cli.exe fleet-profile-apply approved-manifest.json APPROVED_SHA256 C:\TrustedJournals --stdin --silent

Existing SVP is an explicit alternative to the default password-free pilot. The GUI offers the same planning choice. It accepts only supported Lenovo families with a known existing SVP and the previously implemented Opcode or Legacy authentication API. Disk, certificate or unknown protection is blocked. A schema-2 protected manifest binds each eligible plan to its observed interface and password-state flags as well as its FQDN and SMBIOS UUID fingerprint. The local apply command requires explicit --stdin for a protected plan; it will not silently fall back to another mode. The original schema-1 password-free path remains supported without --stdin.

Only a trusted local secret producer should supply one supported ASCII password via redirected standard input, followed by EOF (optional LF or CRLF). No credential is accepted as a command-line argument, stored in the manifest, or explicitly written to logs. Do not use plaintext files, shared scripts, GPO parameters, environment variables, or an untrusted producer as a password source. The producer must close its stream; stdin reading can block if it does not. This is an input interface, not an encrypted secret broker. An approved AlreadyMatched target does not consume a password. Passwords remain transient cleartext strings in managed memory and local WMI buffers; memory erasure cannot be guaranteed. The supported password subset follows the existing guarded local authentication policy.

The local operation repeats identity, auth capability, plan, firmware selection, backup and pre-write validation, uses the existing protected batch stage/authenticate/save implementation, and records an attempt before mutation. Failed authentication or uncertain results stop; there is no retry, password discovery, alternate authentication, reboot or remote credential transmission. This only applies the narrow existing pilot setting allow-list and does not change the SVP itself. Hardware and real domain validation are required before rollout.

### Mixed authorization and GPO/FOG startup dispatch

    LenovoBIOSManager.Cli.exe fleet-profile-plan targets.json profile.json new-manifest.json --auto-auth --silent
    LenovoBIOSManager.Cli.exe fleet-profile-dispatch approved-manifest.json APPROVED_SHA256 C:\TrustedJournals check --silent
    LenovoBIOSManager.Cli.exe fleet-profile-dispatch approved-manifest.json APPROVED_SHA256 C:\TrustedJournals apply --silent

Auto-detect SVP (the default in the graphical planner) prepares password-free and supported existing-SVP rows in one manifest, without reading or trying any password. Existing CLI planning defaults are unchanged. After independent review, distribute the pinned manifest and a trusted CLI build with an existing GPO startup script or software deployment system. Do not automatically trust a hash read from the same distribution share. Use a protected local fixed NTFS journal directory created by administrators. The check command only checks the pinned manifest and local domain Lenovo identity; it is not live BIOS readiness or authorization to write. Apply repeats the existing guarded local validation, intent, backup and Save path only for a matching password-free row. A domain Lenovo device absent from the manifest returns NotTargeted (0), a changed/mismatched identity or ineligible/expired row returns Blocked (2), and a protected row returns SvpRequired (3) without attempting authentication. Use the separate explicit local --stdin workflow for protected rows. No GPO creation, automatic remote execution, secret distribution or restart is performed. Save acknowledgment remains exit 3010 and requires post-reboot verification. Non-Lenovo or non-domain clients fail the local identity check. Test on controlled hardware first.

### Profile readback dashboard

    LenovoBIOSManager.Cli.exe fleet-profile-observe approved-manifest.json APPROVED_SHA256 --silent

Run this read-only command on a targeted domain Lenovo after the deployment-managed restart. The output is an observation of current values, not an assertion that a restart or successful firmware write took place. It checks the pinned manifest and local identity, exact model/BIOS, complete inventory and exact setting names. It also works for historical manifests because it cannot write. Exit 0 means observed values match, 3 means differences or unavailable values; failed identity or input validation produces no usable observation. Collect successful JSON observations as unique Profile-*.json files in a controlled central folder using your existing deployment/reporting mechanism. In Dashboard > BIOS profiles, select the original manifest, supply the independently approved hash, select the folder and import. The dashboard distinguishes waiting, matching, different, unavailable and conflicting reports. Imported observations are not authenticated; secure the source folder and verify hardware independently. No password, automatic reboot, remote write or automatic report delivery is added by this command.

### Automatic profile observation delivery

    LenovoBIOSManager.Cli.exe fleet-profile-publish approved-manifest.json APPROVED_SHA256 \\server.example.org\ProfileReports C:\TrustedProfileSpool --silent

Use a separate administrator-provisioned ordinary SMB share (FQDN) with existing per-computer FQDN directories, restricted machine-account write access to each own directory, administrator read access, and a protected local fixed NTFS spool. Run from an existing deployment or startup task as SYSTEM after the planned restart, or repeat periodically for observations. The client does not create shares or change permissions; the administrator must establish SMB authentication, signing/encryption and ACLs. The report is first saved locally, then copied using content-addressed create-only publication with exact readback. Pending reports for another manifest are retained. A bounded 256-report queue prevents unlimited accumulation; inspect full or damaged queues manually. Use Dashboard > BIOS profiles with the same approved manifest hash and central share root. Both flat Profile-*.json files and device folders are supported; device-folder reports must match their filename digest and target. Exit 0 is delivery or NotTargeted, not proof of firmware compliance; inspect Observation and dashboard. No BIOS writes, secret transfer or reboot.

### Profile reporting infrastructure

    LenovoBIOSManager.Cli.exe profile-reporting-plan manifest.json APPROVED_SHA256 auto \\files.example.org\ProfileReports C:\TrustedCli\LenovoBIOSManager.Cli.exe C:\TrustedManifests\manifest.json C:\TrustedProfileSpool C:\EmptyExport --silent
    LenovoBIOSManager.Cli.exe profile-reporting-infrastructure ProfileReportingPlan.json APPROVED_PLAN_SHA256 C:\ProtectedShareParent check --silent
    LenovoBIOSManager.Cli.exe profile-reporting-infrastructure ProfileReportingPlan.json APPROVED_PLAN_SHA256 C:\ProtectedShareParent apply --silent

The planner resolves current AD computer account SIDs and exports a 72-hour review bundle for the eligible manifest roster. The task XML contains only the fixed profile reporting action. Review the exported plan and hash independently. Server setup is local to the named domain file server and can only create a new encrypted SMB share and isolated device directories in an existing protected NTFS parent. Existing resources are never replaced. The task export is separate from setup. Dashboard > BIOS profiles > Reporting setup prepares the plan and opens the existing server/client setup dialogs in profile mode. On targeted clients, run the following commands or use the client dialog:

    LenovoBIOSManager.Cli.exe profile-reporting-client-setup ProfileReportingPlan.json APPROVED_PLAN_SHA256 APPROVED_CLI_SHA256 check --silent
    LenovoBIOSManager.Cli.exe profile-reporting-client-setup ProfileReportingPlan.json APPROVED_PLAN_SHA256 APPROVED_CLI_SHA256 apply --silent

Client setup checks the exact local device, current AD SID, pinned single-file CLI and pinned manifest, and validates the reconstructed task with Task Scheduler. It can create a protected spool and register a new reporting-only task as SYSTEM, never overwriting another task. The task runs at boot and every two hours during the 72-hour plan window. Use existing deployment tooling to distribute the trusted files and invoke setup. No GPO changes, credential distribution, BIOS writing or remote process invocation are performed.

### Smart BIOS Update: fleet catalog review

Select up to 200 eligible domain computer records in Remote / AD and open **Smart BIOS Update**. The module reads CIM hardware identity, BIOS revision and client OS version using the existing Kerberos-only remote connection. It does not require Lenovo's settings provider. It verifies that the system model and computer-system-product name agree on the Lenovo machine type; Windows Server, unsupported OS versions and inconsistent inventory are excluded from catalog lookup.

Four bounded inventory workers feed groups keyed by machine type and Windows 10/11 client version. Two catalog workers request each distinct official Lenovo catalog once per review. Each computer receives its own revision comparison, including explicit incomplete and not-applicable states. A matching image code or empty catalog does not establish full firmware compliance, and revision hints are not permission to update. Inspect Lenovo documentation and exact hardware compatibility separately. Reports retain the catalog and per-device candidates and can be exported as a new JSON file. No firmware file is downloaded, installed or executed by this review.

    LenovoBIOSManager.Cli.exe fleet-firmware-review targets.json --silent

The target list uses the existing explicit FQDN JSON-array format. Exit 0 indicates completed review (including candidates for review and non-applicable devices), 3 incomplete inventory/catalog, 130 cancelled queued work, and 2 invalid input. Cancel stops new work and active HTTP requests; synchronous CIM queries must return. The vendor receives machine type and OS catalog requests, not computer names or passwords. No remote processes, changes to Windows, BIOS updates or reboot. CI exercises simulated grouping, catalog matching and cancellation, not live AD or live Lenovo catalog availability.

### Smart BIOS Update: verified package cache (GUI and CLI)

Create a dedicated local fixed NTFS directory with administrator-controlled write permissions. Do not use a drive root, share, reparse-point directory, or directory writable by untrusted users.

    LenovoBIOSManager.Cli.exe firmware-cache <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <cache-directory> --silent

Provide independently trusted package and signing-certificate SHA-256 pins (not the usual SHA-1 certificate thumbprint). The command refreshes the official catalog for the explicit target machine type and Windows client version, selects an exact unambiguous package, and uses one cache directory per uppercase package SHA-256. Both downloads and cache hits must pass SHA-256, Windows Authenticode trust and exact certificate-pin checks. Metadata must match the fresh catalog, ignoring only the per-device revision comparison. Conflicting or damaged entries are never silently overwritten or deleted. A per-hash exclusive lock prevents concurrent writers; busy invocations fail closed. A new package is downloaded into a unique staging directory and published by same-volume directory rename after verification. Interrupted processes may leave staging directories; inspect and remove them manually only when no operation is active.

JSON output: exit 0 cached/reused for review, 2 rejected/incomplete, 130 cancelled. No confirmation, installer execution, remote write or reboot. Cache entries are review artifacts, not flash authorization; revalidate applicability and trust immediately before any later use. In Remote / AD → Smart BIOS Update, select a completed device and an unambiguous package, then select **Cache package...**. Enter both trusted pins and a dedicated directory. The dialog reports progress, supports cancellation and shows copyable JSON. If any package metadata changes after the fleet preview, refresh the catalog before retrying. The cache is local to the administration workstation, with no SMB publishing, distribution, ACL enforcement or eviction. The directory and ancestors must remain under trusted ACLs. Native signed-package cache validation requires a trusted Lenovo fixture.

### Smart BIOS Update: stage a verified package from an SMB cache

Run firmware-cache on a Windows file server with a dedicated local fixed NTFS directory. Separately publish that exact directory as an ordinary SMB share. Only trusted administrators should have write access; managed domain computers should have read-only access. Configure SMB authentication, signing, encryption and access restrictions through Windows/domain policy; the application does not create shares, change ACLs, force Kerberos, set SMB policy or accept passwords. Do not use guest access. Use an explicit trusted FQDN share root, not an IP address, mapped drive, administrative share, DFS namespace or subdirectory.

On an intended Lenovo Windows client, run from an already authorized deployment context:

    LenovoBIOSManager.Cli.exe firmware-stage <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> "\\server.example.org\LenovoBIOS" <local-cache-directory> --silent

Use independently reviewed pins distributed separately from the share. The client verifies its own Lenovo hardware and OS against the explicit target, fetches its current official catalog, derives the exact share path from the package digest and vendor filename, and copies only that file into a unique local staging directory. The shared metadata is not trusted or read. The local copy is bounded to 2 GiB, checked for length and SHA-256, marked with the Internet zone, verified with Windows Authenticode and the pinned signing certificate, then published atomically. Existing local cache hits are verified without contacting the share. There is no fallback to Internet package download if the share fails, although the official catalog and certificate validation still need their normal network access. Synchronous SMB opens/metadata reads and native Windows trust may delay cancellation. The share is read-only from this command's perspective.

Exit 0 = staged/reused for review, 2 = incomplete/rejected, 130 = cancelled. Output is JSON. No installer extraction, execution, flash, remote process, scheduling, reboot or BitLocker change. This cache format is not the reviewed installer manifest; a separately reviewed local installation workflow is still required. CI tests path policy and simulated copy integrity; actual SMB, AD, vendor signature and hardware tests are required before deployment.

### Smart BIOS Update: local client readiness report

    LenovoBIOSManager.Cli.exe firmware-client-readiness <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <local-cache-directory> --silent

After staging, run this separate command locally on the intended computer using the same independently approved pins. It refreshes the official local catalog, verifies the local Lenovo machine type and Windows version, opens the existing cache lock without creating a file, and checks the existing package metadata, SHA-256, Windows Authenticode trust and pinned certificate again. A missing cache entry is reported, never downloaded. The command uses the existing local diagnostic provider for power and battery, BitLocker, pending restart, UEFI BootNext/Secure Boot and BCD BootSequence. Vendor prerequisites remain a mandatory review item. No installer is extracted or executed, no BIOS or Windows configuration is changed, and no password or recovery key is read. Catalog and Windows trust network access may still be needed.

The output is JSON with computer name (local observation, not an authenticated fleet identity), target fields, diagnostic details, cache verification and installed BIOS comparison. Exit 0 = CandidateForReview, a recognized higher revision hint with all required preliminary observations; exit 3 = ManualReview or NotCandidate; exit 2 = Blocked, including missing, invalid or unverified cache and diagnostics; exit 130 = Cancelled. Unknown ordering, including ThinkPad formats not supported by the conservative desktop comparison, requires manual review. Active or suspended encryption is never a candidate under this pilot. The existing Lenovo WINUPTP warning threshold is 25%; exact release-specific requirements may be stricter. Native queries and Windows trust calls can delay cancellation. Observations are sequential snapshots, not a readiness guarantee. This command does not schedule or authorize firmware installation, and all checks must be repeated before any approved local execution. The existing firmware-preflight command is unchanged. Core decision tests are simulated; real local signed package and hardware validation is required.

### Smart BIOS Update: review-only firmware wave queue

    LenovoBIOSManager.Cli.exe fleet-firmware-queue review.json <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <pilot-count> <wave-size> --silent
    LenovoBIOSManager.Cli.exe fleet-firmware-queue-check queue.json <reviewed-queue-sha256> --silent

Save the first command's JSON output as a new queue file, review the exact targets and SHA-256 independently, and supply that reviewed digest to the second command. Each plan covers one selected machine-type/OS/package cohort from a fresh fleet review, excludes incomplete or nonmatching devices and requires a recognized higher desktop BIOS revision. Fleet review now also collects a hashed SMBIOS UUID and Windows last-boot observation when available. Raw UUIDs are not exported. Review JSON is an administrator-supplied observation, not authenticated attestation. The planner checks its internal consistency and freshness; before every queue check, the pinned plan is validated again. Duplicate fingerprints and target names are rejected. Pilot size 1-10, later wave size 1-50; allocation is alphabetical by FQDN, not a statistically representative selection. Select a representative target set and inspect assignments before use. Plans expire after seven days; original observations must be within two hours of planning.

Queue checks perform bounded Kerberos CIM reads only, match FQDN, model, OS and fingerprint, and compare observed BIOS and Windows boot time against the original plan. The first unfinished wave is shown for review only if all its devices still report their original BIOS and boot. A later wave is shown only when each device in earlier waves reports the expected BIOS version after a Windows boot later than plan creation. A partial wave, offline device, changed identity, unexpected version or source version after restart holds the queue. Cancel stops queued reads. Exit 0 = ReviewWave or CompleteObserved, 3 = Hold/invalid input, 130 = Cancelled. A normal unrelated restart can also hold the queue; a target revision observation does not prove the updater caused it or all firmware components changed. This is not an execution engine, does not consume or replace local client readiness checks, and does not schedule jobs, install firmware, reboot or modify AD. It does not authenticate exported reports or independently validate package compatibility. Actual Windows domain and hardware checks remain necessary.

### Graphical Firmware Deployment Manager

Open **Deployment queue...** in Smart BIOS Update. Select a catalog candidate first to create a new single-cohort queue, or open an existing queue without running a new fleet scan. New plans require the independent package and certificate SHA-256 pins and explicit pilot/wave sizes (defaults: 1 and 10). The table displays all targets, exclusions, original/observed BIOS and per-device messages. Filter by computer, wave or status. Save a new JSON queue and copy its SHA-256 for independent review, or load an existing queue with its previously reviewed SHA-256. Check status makes fresh bounded read-only CIM observations. The result summary identifies the next wave for review or Hold; results export includes the queue digest and check timestamp. Exports never overwrite files; failed exports may leave incomplete files that must not be used. The GUI does not deploy, flash, reboot or approve any device, and does not replace local readiness or independently reviewed installation. GUI rendering, scaling and live domain operations require Windows testing.

### GPO / FOG integration: prepare one wave for staging

    LenovoBIOSManager.Cli.exe fleet-firmware-stage-job queue.json REVIEWED_QUEUE_SHA256 "\\server.example.org\LenovoBIOS" new-job.json --silent

The administrator command loads the independently reviewed queue, runs a fresh bounded Kerberos CIM check, and exports only a current ReviewWave as a new pinned JSON staging job. No job is exported for a held, cancelled or completed queue. Earlier waves must have their expected revision observed after a later boot. The job contains the reviewed queue, selected wave, explicit ordinary FQDN share root, and package/certificate pins. The check must start within 15 minutes of job creation. Jobs expire after 24 hours or at the original queue's earlier expiration. The queue digest in the job is provenance, not authentication of the copied report; independently review and pin the entire exported job.

Run the same Windows CLI on managed clients using an existing trusted GPO computer startup/scheduled-task mechanism, or an existing FOG Windows post-deployment script:

    LenovoBIOSManager.Cli.exe firmware-run-stage-job JOB_JSON REVIEWED_JOB_SHA256 LOCAL_CACHE_DIRECTORY --silent

Use a trusted installed executable, an independently distributed job digest, an existing protected local NTFS cache directory, and domain SMB read permissions. No plaintext credentials, arbitrary command strings, or automatic Internet package download fallback. The client checks its local domain FQDN, exact model/OS/source BIOS and hashed SMBIOS UUID before staging and rechecks identity afterward. Unrelated domain clients outside the selected wave are skipped without SMB package access. A normal later Windows boot is permitted for staging only; it does not advance the separate queue state. The existing verified SMB copy and local readiness checks are reused, including exact fresh catalog metadata and signature pins. Outputs JSON; 0 PreparedForReview or NotTargeted (inspect status), 2 Blocked, 3 ManualReview, 130 Cancelled. A successful stage is not authorization to flash. No installer extraction, execution, remote process, GPO modification, FOG server change, reboot, or recovery-key retrieval. This integration provides deployment inputs and a local Windows command, not an agent, a GPO installer, or a Linux/WinPE workflow. Live domain/SMB, Windows deployment context and hardware validation remain required.

### Explicit approved local execution for a wave (experimental)

    LenovoBIOSManager.Cli.exe firmware-run-approved-wave JOB_JSON REVIEWED_JOB_SHA256 LOCAL_PACKAGE_FOLDER APPROVED_SILENT_MANIFEST_SHA256 --silent

This separate command can launch the existing guarded Lenovo updater on a targeted domain client only after an administrator independently reviews and approves the exact local Silent.json manifest and explicitly deploys this execution command. The staging job and schema-1 cache are not flash approval and are not installer folders. Prepare an existing schema-2 reviewed package folder, verified wrapper, reviewed extracted payload and pinned Silent.json using the separately documented workflow. Source-specific manifests are required; clients with different source BIOS revisions need their own matching manifest. No automatic extraction or conversion of staging artifacts is attempted.

Before use, provision one protected existing fixed NTFS directory at %ProgramData%\LenovoBIOSManager\FirmwareAttempts. Its owner and ACLs, including ancestors, must satisfy the existing conservative BootPathTrust policy. Do not use a user-writable folder or change the location between deployments. The command checks the pinned job, local FQDN/model/OS, SMBIOS fingerprint, original BIOS and original Windows boot. A normal later boot allowed during staging is not permitted for this execution command: refresh and review the queue instead. Within the existing BIOS/boot mutexes, the silent installer checks exact wrapper and signer hashes, approved payload, current official catalog, supported vendor adapter, password-free state, power, BitLocker, restart, UEFI and BCD conditions. An additional final guard matches the approved silent manifest against the job package and fresh local identity.

A durable CreateNew reservation keyed by physical device fingerprint and exact package SHA-256 is flushed before launch; previous or partial reservations block this workflow even with another job hash or package folder. The existing installer intent/outcome journal remains unchanged, and a separate wave outcome is written when possible. A failed reservation, expired job, changed identity or incomplete check stops; no automatic retry or requested reboot. Review an incomplete attempt using the original package folder and the existing firmware-verify command after an independently managed reboot. Do not delete reservations to automate retries. This is local coordination, not a security boundary against administrators or other flashing tools; the original standalone firmware-install path does not use the wave reservation. Never impose a deployment task timeout that can terminate an active flashing utility. Exit codes preserve the existing vendor interpretation (including 3010 only for documented WINUPTP behavior, and 3 for ambiguous or reserved-but-blocked results); NotTargeted returns 0 without execution. No actual GPO or FOG changes are made, and real Lenovo hardware, signed payload and domain validation are mandatory before enabling production execution.

### Collect local wave results after restart

    LenovoBIOSManager.Cli.exe firmware-wave-result REVIEWED_JOB_SHA256 PACKAGE_SHA256 APPROVED_SILENT_MANIFEST_SHA256 --silent

Run this separate read-only command locally as administrator or SYSTEM, using the original reviewed digests. It does not require the old job file or an unexpired job. It locates the permanent device/package reservation in the existing protected FirmwareAttempts directory, checks the local domain identity and SMBIOS fingerprint and matches all three pins, then reads the original trusted package folder's approved manifest, device-bound launch journal and optional vendor outcome. The launch journal must correspond to the recorded reservation and its original BIOS and boot. The existing verifier checks the current BIOS and a subsequent Windows boot. Output is JSON with job/package/manifest digests, computer, wave and verification details. No package execution, network distribution, report-file writes, retry, journal deletion or reboot. Exit 0 TargetVersionObserved (not proof of successful package execution), 3 AwaitingRestartOrReview/NoAttempt/ReviewRequired, 4 source or unexpected BIOS after restart, 2 invalid pins or unavailable local identity. Missing or interrupted journals require manual review; no successful result is inferred from a reservation alone. Collect stdout using existing deployment reporting, and protect reports containing computer identity. No automatic upload or central collector is included. Tests exercise pure reservation and verification policy, not actual hardware or domain deployment.

### Central Firmware Dashboard and common GUI theme

Open **Firmware Dashboard** directly from the main window. The primary navigation is Computers, BIOS Settings, BIOS Updates, Dashboard, WinPE / PXE and Settings. Profiles, comparison and inventory export are in BIOS Settings; domain and BIOS credentials, application updates and theme are in Settings. Dashboard embeds firmware reporting/history, pilot results and deployment health in separate tabs. Client setup and manual acceptance remain explicit specialized dialogs. All WPF windows use the shared .NET Fluent theme (System by default, Light or Dark during the session). The existing PerMonitorV2 manifest is retained. A shared window layout policy applies Segoe UI and layout rounding to all menus/dialogs and constrains the initial window size to the current monitor work area in logical pixels. WinPE/WIM, Live Boot, BIOS download/installer review, network preparation and Profiles also have adaptive scrollable forms, with separate result and action areas. Hard-coded dim gray text was removed from the ISO builder for theme compatibility. Existing operations and safety confirmations are unchanged. Actual Windows rendering, monitor transitions, small-screen layout and 200% DPI still require visual testing; complete Russian/Hebrew localization is not included in this change.

The dashboard reads a selected existing local or SMB report directory, top-level JSON only. Collect each client's firmware-wave-result stdout into a separate immutable file using your existing deployment reporting mechanism and authenticated, access-controlled transport. The dashboard does not create a share, upload reports, execute packages or write to clients. Import validates bounded report shape, timestamps, target names, digests, exit codes and BIOS/restart consistency, deduplicates identical file bytes, shows import issues, and stops at 5000 files (256 KiB each). Reports are not cryptographically authenticated; use trusted collection and verify independently. Malformed or unidentifiable reports appear as import diagnostics. For one wave, load its original job JSON and independently reviewed SHA-256 under Job scope. Historical job loading is for reporting only, even after expiry; staging/execution still use the existing live expiry checks. Expected devices without a matching report are shown as NoReport. All-jobs mode shows latest imported observation per computer plus full history; it cannot infer missing devices. Conflicting latest observations require review; timestamps older than 24 hours are marked stale, not invalidated. Export a new JSON snapshot; no overwrites.

    LenovoBIOSManager.Cli.exe firmware-dashboard REPORT_FOLDER --silent
    LenovoBIOSManager.Cli.exe firmware-dashboard REPORT_FOLDER JOB_JSON REVIEWED_JOB_SHA256 --silent

Exit 0 = import completed, 3 = import issues or file limit reached; neither indicates successful firmware installation. The history remains in the source files, not a separate database. No automatic retry, flash or reboot. Tests cover import, deduplication, report validation, conflicts and missing devices.

### Central SMB report publication and protected local spool

Provision a dedicated report share separate from the package cache. Create one lowercase FQDN directory per targeted domain computer. Give that computer account only the rights needed to create/write/rename and read back its own files; grant collectors read access across the root. Do not grant Domain Computers write access across other clients' folders. Require authenticated SMB with signing/encryption via domain policy; no guest access. The application does not provision shares or ACLs. Client-writable files are not authenticated attestation; archive them server-side under separate protected ACLs when needed.

    LenovoBIOSManager.Cli.exe firmware-publish-result JOB_JSON REVIEWED_JOB_SHA256 APPROVED_MANIFEST_SHA256 "\\server.example.org\FirmwareReports" LOCAL_SPOOL_DIRECTORY --silent

Use an existing GPO or FOG Windows scheduled reporting task and trusted original job/pins. Historical jobs may be expired. The spool is an existing dedicated fixed local NTFS directory protected by the same conservative BootPathTrust owner/ACL policy as firmware journals. Use one spool directory per computer and a stable trusted report share destination per job. The command checks wave membership and local device identity, obtains a separate exclusive spool lock, and durably stores a fresh read-only observation before attempting network delivery. Reports for the current job and manifest are published using flushed temporary files and same-directory non-replacing renames. Exact existing remote bytes count as delivered; conflicting files are preserved. Remove a local pending file only after exact remote readback and local revalidation. Other jobs' reports are retained; use their original reviewed job and manifest to deliver them. A 256-entry cap bounds the spool. If full, drain the selected backlog without capturing a new report; over-limit or corrupted entries require administrator review. Interrupted temporary files may remain and require manual cleanup when no operation is active. Non-target clients skip share and spool access. Exit 0 = published or non-target; 2 = blocked; 3 = delivery pending/incomplete or review. Nested Report.Status is the firmware observation. Retry the reporting command only, never firmware based on delivery status. No permanent agent, automatic task installation, server daemon, firmware execution or reboot.

Select the central root in Dashboard and enable Auto refresh (60 s) if desired. One level of FQDN device directories and existing flat JSON are supported. Published filenames and device folders are checked before deduplication. Temporary files are ignored. Refresh runs without overlap while the window is open, retains the previous timestamped snapshot if interrupted, and stops on cancel or close. Each import is capped at 5000 JSON files and 5000 directories. Archive history separately under your retention policy. Native SMB/AD, spool ACL, interruption and hardware tests remain necessary.

### Reporting infrastructure and scheduled-task preparation

    LenovoBIOSManager.Cli.exe fleet-reporting-plan JOB_JSON REVIEWED_JOB_SHA256 SILENT_JSON APPROVED_MANIFEST_SHA256 auto REPORT_SHARE CLIENT_CLI_PATH CLIENT_JOB_PATH CLIENT_SPOOL_PATH EMPTY_EXPORT_DIRECTORY --silent

Use the original job and independently approved exact Silent.json (its bytes are verified), a separate trusted report share, and literal protected absolute local client paths. The job may be historical. The planner uses the existing authenticated Kerberos LDAP connection to resolve each selected wave member's enabled workstation computer account and object SID. All targets must belong to that domain and share the exact original BIOS of the approved manifest. Ambiguous, disabled, missing or duplicate identities and mismatched manifest/package pins are rejected. Mixed original BIOS revisions require separate reviewed waves/manifests. The exported plan is an observation of current AD accounts, not a reservation of their identities. Revalidate SIDs and scope before using the plan.

The existing empty export directory receives ReportingPlan.json (exact FQDN, SID, UNC destination and task parameters), ReportingTask.xml (standard Windows Task Scheduler XML), and SHA256SUMS.txt written last. No overwrite. A partially exported directory without valid matching checksums is not a usable bundle. The XML runs only firmware-publish-result as LocalSystem, at startup with a two-minute delay and every two hours for a bounded 72-hour reporting window; starts are non-overlapping. The execution limit applies only to this reporting task, never to a BIOS updater. Use the unique task name in the plan, review the XML and distribute the original approved job to the protected client location. Deploy the trusted executable and protected local spool separately. Import the XML into Task Scheduler or use the equivalent settings in an existing GPO Scheduled Tasks policy targeted to the intended computers. This is not a GPO backup or direct GPO import. Delete or disable the task after the reporting window and create a new reviewed plan if later reporting is required.

The planner does not create shares, apply ACLs, register tasks, modify AD/GPO or flash firmware. Provision the listed per-computer directories on the verified SMB server and configure exact SID-based permissions following the previous section. Treat the manifest, plan and task files as administrator-controlled artifacts; never take a task XML from an untrusted report share. Core tests verify the generated XML shape, exact command and identity policy; actual Task Scheduler registration and live Kerberos/SMB/ACL testing are not yet claimed.

### Local reporting infrastructure setup (experimental)

    LenovoBIOSManager.Cli.exe reporting-infrastructure REPORTING_PLAN_JSON REVIEWED_PLAN_SHA256 EXISTING_LOCAL_PARENT check --silent
    LenovoBIOSManager.Cli.exe reporting-infrastructure REPORTING_PLAN_JSON REVIEWED_PLAN_SHA256 EXISTING_LOCAL_PARENT apply --silent

Run on the actual Windows domain member file server named by the report share, elevated. Domain controllers, workstations, aliases and cross-domain destinations are excluded in this initial implementation. Provide the independently reviewed ReportingPlan.json digest from the reporting bundle and an existing dedicated protected local NTFS parent satisfying BootPathTrust. The new root is a previously nonexistent child named after the share. Check authenticates the same AD domain, re-resolves exact workstation SIDs, validates the local server and parent, and checks that the share name and root are unused. Apply repeats checks, creates the new root administrator-only, creates each protected child ACL with only SYSTEM/Administrators and the exact computer SID, then adds root traverse rights. Clients can create files in their own directory and modify those files, not create subdirectories or delete the directory itself. Clients may modify their own report files, so reports are not immutable attestation.

Uses the documented MSFT_SmbShare.CreateShare API with explicit share DACL, encryption enabled, access-based enumeration and offline caching disabled. Verifies local ACLs and share settings by readback. Does not alter global SMB settings, existing resources, GPO, tasks or firmware. A failure after creation begins leaves partial resources for manual review; there is no automatic rollback or takeover of existing folders/shares. Test with actual domain computer accounts before use, including cross-client access denial, publication and readback. Server-wide SMB authentication/signing policy remains an administrator prerequisite. CI checks pure plan policy; actual native share creation, access and domain integration require a separate controlled Windows member server.

### Graphical Infrastructure Setup

Open **Infrastructure setup...** from Firmware Dashboard. Browse to ReportingPlan.json, enter its independently reviewed SHA-256 and choose the existing protected local NTFS parent. Preview shows the exact new local root, target share, individual computer SIDs, expected folder access and expiry. Check server runs the read-only native preflight. Create new share is available only after a successful check on the same inputs; input changes invalidate that check and a check older than five minutes requires another check. The GUI confirms creation explicitly; the existing CLI retains a non-interactive apply mode. Native creation revalidates the plan, AD identities and target server, and uses exclusive CreateDirectoryW with a supplied security descriptor rather than accepting an existing directory. The same native limitations and partial-resource warning apply. Dashboard auto-refresh pauses while the wizard is open. This does not generate a reporting plan, install client tasks or prepare the client spool; those remain separate workflows. CI does not prove live SMB creation or visual behavior at 200% DPI.

### Local Client Setup Wizard (experimental)

Open **Advanced → Client Setup** or run elevated on a targeted Windows client:

    LenovoBIOSManager.Cli.exe reporting-client-setup REPORTING_PLAN_JSON REVIEWED_PLAN_SHA256 APPROVED_INSTALLED_CLI_SHA256 check --silent
    LenovoBIOSManager.Cli.exe reporting-client-setup REPORTING_PLAN_JSON REVIEWED_PLAN_SHA256 APPROVED_INSTALLED_CLI_SHA256 apply --silent

Use the unexpired reviewed reporting plan, independently approved hash of the installed single-file CLI, and the original pinned job already deployed at its planned local path. The executable must be in a dedicated protected local NTFS directory containing only that executable. The job must be a protected local file. All parent directories must already exist and satisfy BootPathTrust; no recursive installation of the binary or job is performed. The spool and %ProgramData%\LenovoBIOSManager\FirmwareAttempts must be separate protected child directories. Existing directories are reused only if their ACLs exactly match the intended protected SYSTEM/Administrators ACL. Missing leaf directories are exclusively created with that ACL; no existing ACL repair. This setup does not prepare the package cache or an installer folder.

The command reconstructs the fixed reporting-only task XML, rejects arbitrary commands or XML, verifies the local job roster and hardware identity and re-resolves the exact AD computer SID. Non-target clients skip changes. Check uses the local Task Scheduler COM validation-only flag. Apply repeats prerequisites and creates a new task as SYSTEM with a protected task ACL and create-only registration; no overwrite or explicit Run. The reporting schedule may run when due, possibly immediately. The GUI enables Apply after a successful check on the same inputs for five minutes and requests explicit confirmation; CLI apply remains silent. Task lifetime is the original plan's 72-hour window, not extended by setup. Failure after creation begins may leave partial resources; inspect them instead of automatically replacing or rolling back. The CLI is not copied or installed, and no firmware execution, stage job, reboot, GPO change or service installation is part of setup. Native Task Scheduler validation, actual SYSTEM report publication, directory ACLs and visual DPI testing must be tested on Windows before production.

### Manual pilot acceptance checklist

    LenovoBIOSManager.Cli.exe pilot-acceptance-template 0.1.0-rc.2 REVIEWED_ZIP_SHA256 Acceptance.json --silent
    LenovoBIOSManager.Cli.exe pilot-acceptance-check Acceptance.json 0.1.0-rc.2 REVIEWED_ZIP_SHA256 C:\PilotEvidence --silent

Open **Dashboard → Pilot results / acceptance → Pilot acceptance...** for the graphical editor. Enter independent package pins, create or open a checklist, select each case, and record actual results. Add already redacted local evidence to the chosen existing folder, save a new JSON file, then check its evidence. Editing invalidates the saved check; externally changed manifests are detected. The template contains 15 required cases, all NotTested. Record only actual test results, dates, tested environment and concise redacted notes. Store evidence in a separate trusted local folder as uppercase SHA-256 plus .evidence, with each digest listed in the corresponding item. Hashes bind exact evidence bytes, not authenticity. The tested version and independent ZIP digest must match; the checker does not validate the ZIP itself or transfer approval between builds. Pass/Fail requires evidence; missing, changed or oversized evidence prevents completion. ReadyForManualReview (exit 0) is not Stable approval, and all other valid states return 3. No firmware, domain, task or release action occurs.

### Pilot Results Dashboard

Open **Dashboard → Pilot results / acceptance** and select a dedicated folder containing only original hardware and domain pilot JSON reports. Or run:

    LenovoBIOSManager.Cli.exe pilot-dashboard C:\PilotReports --silent

The dashboard imports schema-1 observations, excludes byte-identical duplicates, checks field sets, timestamps and status consistency, groups hardware reports by exact model/BIOS, filters report types/statuses, and exports the entire imported snapshot to a new JSON file. It reads only top-level JSON files, at most 1,000 files of up to 64 KiB each. Invalid, oversized and redirected files are reported; import truncation is explicit. Exit 0 indicates a nonempty complete import of observed reports, not Stable approval; 3 indicates review, no reports or incomplete import. No unique device identity is recorded, so counts are reports, not computers. Hardware and domain results cannot be joined. All imported evidence is unsigned; the Stable review tab lists manual checks, never auto-approves. Review model metadata and filenames before sharing. Use a trusted local collection folder; no automatic network access.

### Read-only domain pilot evidence

    LenovoBIOSManager.Cli.exe pilot-domain-evidence ReportingPlan.json REVIEWED_PLAN_SHA256 --silent

Use an unexpired independently reviewed infrastructure plan. This smaller diagnostic requires neither a local firmware job nor a registered reporting task. It validates the plan and local domain/roster identity before network access, then re-resolves the exact enabled workstation account using the existing signed/sealed Kerberos LDAP connection and checks its SID against the reviewed plan. Under LocalSystem only, it checks read access to the exact own report directory. No other directory is probed, no file content is read and no files, credentials, tasks, firmware or directory objects are changed. A successful read is not proof of machine-account SMB authentication, encryption, write access or isolation. Confirm those separately on the file server. User-mode runs explicitly skip SMB. The JSON uses fixed statuses instead of account names, SIDs, paths and raw error messages. It is not signed acceptance evidence.

Exit 0 = limited observations completed; 2 = blocked or not targeted; 3 = review required. Native network operations may wait on Windows timeouts. Use only dedicated pilot clients and server.

### Deployment Health Check

Open **Advanced → Deployment Health** or run elevated on the intended Windows client:

    LenovoBIOSManager.Cli.exe deployment-health REPORTING_PLAN_JSON REVIEWED_PLAN_SHA256 APPROVED_CLI_SHA256 --silent

Checks the unexpired pinned reporting plan and original job, device identity, DNS for DC and report server, signed/sealed Kerberos LDAP and computer SID, installed CLI digest, protected NTFS spool and pending report integrity, protected attempt journal, own SMB directory read access, registered reporting task action, actual SYSTEM service-account principal and selected task settings/triggers, last scheduler result and current Lenovo catalog package metadata. After validated targeting, independent checks continue after failures. Initial invalid plan, job or device identity prevents further checks. GUI provides recommendations, cancellation and new JSON export. Exit 0 = ChecksPassed or NotTargeted, 2 = Blocked, 3 = ReviewRequired, 130 = Cancelled. Native calls may delay cancellation. This is not a full task ACL audit, task execution, package signature check or proof of SMB encryption, write rights or isolation. Interactive SMB access requires review because it does not prove access as SYSTEM. No firmware execution, repair, test writes, configuration changes or automatic retry. Real domain, Windows task normalization, native APIs and hardware testing are still required.

### User preferences

The Windows GUI remembers theme and normal main window size in HKCU. Dashboard can explicitly remember or forget a local directory or ordinary FQDN share root. Loading preferences never opens a share, starts refresh, or authorizes deployment. Changing folder stops automatic refresh. No credentials or approval hashes are stored. Windows restart and DPI visual verification remain required.

### Application update discovery

Opening a prepared version or a separately verified older version now waits for bounded startup observation (25 seconds). The launched process must remain alive and expose its own visible, responsive main window with the exact expected application-version title for two seconds. This is a startup check, not full functional or firmware validation. The previous session closes only after readiness is observed; early exit, timeout or an observation error leaves it open. No candidate process is terminated automatically, no existing installation is changed, and another version launch in that application session is blocked after an attempted switch. Inspect any candidate process before another BIOS operation. Older versions without the expected main-window title cannot be confirmed automatically.

Guided preparation reuses a protected content-addressed archive directory keyed by release version and the independently approved SHA-256. Each preparation still refreshes release metadata and validates the cached ZIP size, digest and exact layout. A missing installed version can be staged again from the cached ZIP; an existing version must match every archive file. Conflicting caches or installed files are preserved and rejected, never overwritten or silently redownloaded. Existing randomly named archives from older builds remain available through manual ZIP verification. The independent approval requirement is unchanged.

Open **Settings → Application Updates**, or run `LenovoBIOSManager.Cli.exe app-update-check stable --silent` (or `preview`). Stable excludes prereleases; preview includes both. Uses the current assembly informational version and bounded HTTPS GitHub Releases metadata from this repository only, without redirects, cookies or credentials. Searches the first 30 entries, ignores unsupported tag formats, rejects duplicate versions and validates the exact versioned Windows x64 ZIP asset if present. The expected asset is LenovoBIOSManager-VERSION-win-x64.zip. The published SHA-256, if provided by GitHub, is informational, not an independent signature or authorization. A release may exist without a compatible asset. Opens only the constructed project release page on explicit request. No background check outside the explicitly opened Updates window, unattended executable download, in-place replacement, restart, rollback or firmware operation yet. No release has been published as part of this change. Core tests cover selection, channel ordering and asset validation.

### Verified application ZIP staging

CI also creates a release-shaped ZIP and SHA-256 file using pack-release.ps1, with an exact allowlisted GUI, CLI, WinPE executable, optional WinPE config, README and LICENSE. No release is automatically published. Download a reviewed release ZIP using its project release page and obtain its independently trusted SHA-256. The digest next to an archive is not a signature. Package check verifies the exact archive hash, bounded file count and expanded sizes, canonical names, absence of symlinks and all file digests.

    LenovoBIOSManager.Cli.exe app-package-check ZIP VERSION APPROVED_SHA256 --silent
    LenovoBIOSManager.Cli.exe app-update-stage ZIP VERSION APPROVED_SHA256 EXISTING_PROTECTED_PARENT --silent

Stage runs elevated, requires a newer version label and existing protected fixed NTFS parent, validates the archive before creating a protected incomplete directory, extracts using exclusive new files, verifies path ACLs, and renames to a new version directory only after completion. The independently approved digest must correspond to the intended version; the supplied version label is not proof of binary identity. Incomplete folders must not be executed. No automatic execution, replacement, deletion, shortcut switching or rollback of settings/tasks. The previous installation is preserved and can be used manually after closing the newer version. Existing reporting tasks keep their original executable path; no migration occurs. Tests cover archive shape, digests, duplicate/traversal/symlink rejection and no overwrite. Native protected staging still needs Windows testing.

### Application version management GUI

Settings → Application Updates → Advanced / manual ZIP and rollback accepts a locally obtained ZIP, its independently approved SHA-256, a version label and existing protected fixed NTFS parent. Verify ZIP is read-only; Stage new version requires elevation and a newer version. Open verified version accepts a different (including older) already staged version, verifies the complete extracted tree against the pinned archive, rejects extra/missing/changed files and redirected paths, and opens the verified GUI directly without a shell. The old window closes after process creation; this is not proof the new application initialized. Switching is disabled after a BIOS write attempt in the current main window. Rollback means choosing a previously staged version with its independently approved archive; no settings, scheduled tasks, firmware or GPO are reverted. No persistent trust in a cached approval, executable overwrite, automatic release download or version deletion. The version label and archive approval must be independently matched by the operator. A separate administrator-protected installation parent is required; administrators remain trusted. CLI `app-version-verify ZIP VERSION APPROVED_SHA256 PROTECTED_PARENT --silent` only verifies, never launches. Real WPF launch/switch, ACL and rollback behavior need Windows testing.

## Roadmap

- Validate actual ThinkCentre M700/M900 and current M-series generations; add model-specific capability adapter using observed firmware results. No guessed aliases.
- Profile comparison/import and batch dry-run; modern/legacy authentication with protected secrets and explicit authorization.
- Separate UEFI BootNext and WIM/ISO boot staging with BCD backup, Secure Boot/BitLocker checks and cancellation.
- Validate the separate WinPE CLI on real ADK images and Lenovo hardware; then add controlled provisioning when available. Ordinary WinPE does not activate SDBM.
- Official signed Lenovo BIOS update packages, remote AD/FOG workflows, localization EN/RU/HE and signed portable distribution.

## References

- https://docs.lenovocdrt.com/ref/bios/wmi/wmi_guide/
- https://docs.lenovocdrt.com/guides/tbct_v2/
- https://docs.lenovocdrt.com/ref/bios/sdbm/
- https://learn.microsoft.com/dotnet/api/system.management.managementobject.invokemethod

Lenovo BIOS settings and values are case-sensitive and model-specific. This project is not affiliated with Lenovo. No hardware validation or actual firmware writes have been performed in the authoring environment. The included simulated test harness must be run on Windows for its BIOS write-path tests. BootNext tests cover pure policy and parsing, not native firmware mutation. No CI step invokes boot-next or boot-cancel.

## License

MIT. See LICENSE.

### Layered live remote diagnostics (preview.7)

The computer roster has separate Access and BIOS read columns. Access checks may establish Windows WMI connectivity, matching domain identity, Lenovo manufacturer and the vendor namespace. BIOS read remains Not tested until an explicit settings query returns its own evidence. A namespace connection does not establish permission to read Lenovo_BiosSetting. Open Details / diagnostics for the selected account's most recent access observation and last explicit BIOS read, including distinct timestamps and stage/HRESULT-based advice; the same evidence appears in the explicit read result. A successful settings observation is not permission to change firmware. No independent ICMP or TCP reachability probe, remote repair, ACL/firewall modification, password retry or authentication downgrade. Diagnostics are kept in memory, cleared on directory refresh, and do not modify existing report JSON schemas. Live domain behavior still requires pilot verification.

### Guided application update (preview.7)

Opening Settings / Application Updates performs one release discovery request; changing channel requires another explicit check. Obtain the independently approved ZIP digest before Download and prepare. The published API digest is not automatically accepted as trusted. The protected parent defaults to Program Files; change it to an existing independently controlled local NTFS directory if required. Elevation and existing ACL checks are mandatory. Downloads permit at most two HTTPS redirects only to the GitHub release-asset CDN paths, with no cookies or credentials; exact advertised length and pinned digest are mandatory. A refreshed release must match the reviewed metadata. The archive and separate installed version are retained for verification and rollback. Incomplete staging/download directories are never executed. Open prepared version confirms and re-verifies the entire installed tree against the independently pinned ZIP before opening; the old GUI closes only after a process starts. No signature or unattended release trust is inferred from published hashes. Manual rollback still requires an independently pinned archive and verified installed directory. CI uses protocol and UI fixtures, not actual release CDN downloads or installed-version switches.
