# Preview pilot acceptance

The preview releases are not production-approved stable releases. Use a non-critical Lenovo with physical access and a documented recovery procedure. Never use the fixture executables as programs.

| Area | Acceptance evidence |
| --- | --- |
| ThinkCentre / ThinkPad / ThinkStation | Record exact machine type, BIOS revision, Windows version and supported WMI methods. Confirm Scan, selections and read-only profile comparison. |
| Display | Verify 100%, 150%, 200% scaling, theme changes, readable controls and restart preferences. |
| Firmware catalog | Verify exact model and package metadata, source and target BIOS, independent package/signer pins. No silent launch without vendor-specific review. |
| WinPE / boot | Test on a dedicated recoverable pilot only. Confirm Secure Boot, BitLocker recovery readiness and return to the original boot configuration. |
| Firmware update | Use a single approved pilot, stable power, verified recovery procedure and vendor prerequisites. Record before/after versions and reboot evidence. Never repeat because reporting failed. |
| AD | Verify exact account SID and authenticated DC. Confirm missing, disabled and replaced accounts are rejected. |
| Reporting infrastructure | Use an isolated member file server and dedicated share. Test machine A cannot list/write machine B's directory; verify encryption and share/NTFS rights. |
| Client setup | Validate reporting-only SYSTEM task, ACL and expected command; inspect task history and expiration. |
| Network outage | Disconnect only the test client; confirm pending files remain, then reconnect and verify idempotent report delivery. |
| Dashboard | Verify missing, stale, conflicting and observed reports are distinguished, import limits disclosed, and exports accurate. |
| Application updates | Check preview discovery; verify approved ZIP; stage to protected directory; test switch and manual rollback without changing existing tasks. |

Record pass/fail/not-tested, exact application version, OS build, model, relevant error and reproduction steps. Remove credentials, serial numbers, recovery keys and domain-specific identifying data before sharing logs. Native CI includes isolated filesystem, temporary SYSTEM task and encrypted loopback SMB fixtures. It does not exercise a live domain, real firmware, SMB machine-account authentication, production reporting task registration or actual OS DPI switching. Stable requires explicit review of pilot results, not simply successful compilation.

## Stateful BIOS simulator

Core.Tests includes test-only synthetic ThinkCentre, ThinkPad and ThinkStation profiles behind the actual IBiosProvider and IAuthenticatedSettingSession interfaces. It drives the existing single-setting, profile and password policy/services, simulates pending versus committed settings, explicit simulated reboot, legacy and opcode authentication, password rotation, invalid inventory, stale previews, rejected stages and saves, and a lost response after Save. BootOrder remains read-only under the production allow-list. These are synthetic behaviors, not vendor-certified model data, actual WMI schema emulation, physical boot, firmware flashing or hardware validation. No simulator switch is included in the production application. The simulator never stores real credentials; only fixed test strings exist in test code.

## Firmware update simulator

The stateful synthetic firmware workflow exercises the real wave eligibility, exact device/package reservation naming, vendor return interpretation, boot verification, reservation binding, queue and dashboard policies. It creates disposable local journals only. Scenarios include no attempt, acknowledged process exit, ongoing or missing response, partial reservation, repeat attempt, source/other/target version after simulated reboot, changed hardware, wrong package and changed prelaunch boot, plus all fixed silent adapters. No installer is started or stopped; no hardware, native WMI, BitLocker, actual power, live SMB or boot operation is performed. Simulated evidence does not authorize firmware execution or replace a hardware pilot.

## Enterprise delivery simulator

Core.Tests drives the actual production per-file delivery routine with protected-source and destination validation callbacks replaced by local test fixtures. It verifies an outage before publication, interruption after publication, idempotent recovery, independent job/manifest scope, wrong device and corrupted pending files, remote conflict preservation and dashboard folder identity validation. AD account matching and reporting-task policy are checked using synthetic SID and XML data. This is not a live SMB server, AD/Kerberos implementation, ACL access test or GPO deployment. Real authenticated destination and source validation remain in the native publisher.

Native Windows CI also submits an actual generated reporting task to Task Scheduler COM with TASK_VALIDATE_ONLY. The random task name is checked for absence before and after validation, including a malformed XML rejection fixture. No task is registered, run, modified or deleted. This validates the Windows XML/API boundary, not live SYSTEM execution or domain deployment.

## WPF smoke tests

Windows CI runs an STA WPF integration executable against the actual GUI assembly. It constructs all 29 known window types using inert fixture inputs, verifies main menu controls, measures three logical work-area sizes with System/Light/Dark themes, and opens six safe windows through native HWNDs. The selected windows are also rendered to memory at 96 and 192 DPI; this is not actual operating-system DPI switching, visual clipping inspection or full UI automation. No firmware or deployment action is clicked; the local acceptance workflow is exercised separately. Windows with automatic WMI/LDAP/boot reads are constructed without showing them. The disposable CI profile may load or save GUI preferences. No firmware actions, network discovery, task registration or boot changes are intended.

Preview.2 incorporates the native Task Scheduler fixes found in builds #73 and #74. Build #75 passed the corrected validation-only path, simulated tests and WPF smoke tests. This establishes neither actual task registration nor real hardware acceptance.

## Native SYSTEM task execution fixture

Windows GitHub Actions CI explicitly opts in to a uniquely named, create-only temporary task. The fixture uses the production registration boundary and SYSTEM principal, removes all automatic triggers, runs only a fixed local identity command with a one-minute limit, checks the LocalSystem SID, and removes its own task and protected directory. Normal local integration runs remain validation-only. No production reporting task, AD/SMB access, BIOS change, or firmware execution occurs in this fixture. CI must pass before merging.

## Native SMB loopback fixture

Disposable Windows CI explicitly opts in to a uniquely named temporary encrypted share using production WMI share creation and ACL helpers. A synthetic SID roster checks descriptor structure; the elevated runner accesses the loopback UNC. Real SMB delivery, conflict preservation, share removal/recreation and pending-report recovery are exercised. No server service, firewall, authentication policy or existing share is changed. This does not establish AD computer-account authentication, per-client effective access or network-path encryption on a separate domain client. Default local integration remains nonmutating for SMB.

## Effective local client ACL integration

On a standalone disposable Windows CI runner only, the opt-in fixture creates two unique temporary nonadministrator local accounts with random ephemeral passwords, obtains local network-logon tokens, and performs real NTFS file operations with each impersonated token. It checks own-folder delivery and readback, forbidden root enumeration/writes, subfolder creation and folder deletion, sibling directory and report access, and administrator readback. It removes its own directories and accounts. No domain identity, group membership or authentication policy is changed. This proves effective local NTFS isolation only, not domain machine-account or remote SMB authentication.

## Effective SMB client access integration

The same CI-only client ACL fixture also runs with two new real local accounts and outbound credentials, against a uniquely named temporary encrypted loopback UNC share configured by the production WMI and ACL helpers. It repeats effective access and isolation checks through SMB. The server-side open-file record must match the exact test account and physical report path; the exact open-file record must report encryption and its matching SMB session must confirm the same account and SMB 3.x dialect. No domain accounts, persistent shares, authentication policy or firewall settings are changed. The fixture cleans up only its own accounts, share and folders. This does not prove remote-client Kerberos or Active Directory deployment behavior.

## Read-only pilot evidence

On each non-critical pilot Lenovo, run the CLI from CMD, initially without elevation:

    LenovoBIOSManager.Cli.exe pilot-evidence --silent > Pilot-Standard.json
    echo %ERRORLEVEL%

Optionally repeat from an already elevated CMD into a different filename (redirection can overwrite an existing file). The command performs local WMI inventory and reads selections for exact, unambiguous pilot allow-listed names only. It never stages/saves BIOS settings, handles credentials, launches an installer, registers a task, changes boot configuration or contacts a domain or catalog. It does not elevate or prompt.

Exit 0 (Observed) means the limited inventory and selection observations completed without the report's review flags, not that any write is authorized or any hardware acceptance test passed. Exit 2 (NotLenovo) means a non-Lenovo manufacturer was reported. Exit 3 (ReviewRequired/Unavailable) means incomplete or uncertain evidence. Unknown manufacturer is unavailable, not confirmed non-Lenovo. The report counts settings/warnings and records known class presence and selection counts/current-value match, not raw BIOS rows, selection values or exception messages. Firmware-reported model/product/family/version, OS version, capture time and password-state mask remain potentially identifying metadata; review before sharing. The report is not signed or anonymous.

Record the remaining manual pilot results separately: real GUI scaling, controlled BIOS write and reboot verification, exact package review, live AD/Kerberos and machine-account SMB isolation, WinPE recovery, and application update/rollback. Do not infer success from a JSON report or a green CI run.

## Read-only domain pilot evidence

Use the preview.4 or later CLI and the original, unexpired reviewed infrastructure plan:

    LenovoBIOSManager.Cli.exe pilot-domain-evidence ReportingPlan.json REVIEWED_PLAN_SHA256 --silent

This command does not require a local job file, catalog access, or an existing reporting task. It checks the pinned plan, local domain membership and exact roster target, then reuses the production signed/sealed Kerberos LDAP workstation-account resolution to check the computer SID. Mismatched or unresolved accounts prevent SMB access. A standard/elevated user run can observe LDAP but reports RequiresLocalSystem for SMB. Run the same command under an already authorized LocalSystem context on the dedicated pilot client to observe own-folder read access. It does not install a SYSTEM task or elevate itself. Do not use stored credentials or change the domain/firewall policy for this check.

The report excludes raw identity strings, SIDs, share paths and exception details. Observed means only that these limited checks completed; the JSON is unsigned, not attestation. Confirm the client computer account, SMB 3.x encryption and exact open-file path independently on the isolated file server; a folder listing does not itself prove these. Actual delivery, denied sibling access, interruption/recovery and cleanup still require the separately documented pilot. No live domain is available in CI; core tests cover only synthetic identity/plan/LDAP/SMB callbacks.

## Pilot Results Dashboard

Collect original JSON outputs in one dedicated trusted local folder (do not mix exported dashboard snapshots or unrelated reports with original observations). Use Dashboard → Pilot results / acceptance, or the silent pilot-dashboard command. The importer validates the report schema, required field sets, known statuses and selected consistency rules, bounds input size/count, excludes byte-identical duplicates, and reports rejected files. Model/BIOS groups count hardware reports, not distinct computers; repeated observations can belong to one machine. Domain observations contain no join key. Neither a valid schema nor the Observed status proves authenticity, real hardware, a successful update, or pilot acceptance. Stable acceptance is always ManualReviewRequired. The UI provides report details, model grouping, diagnostics and a manual checklist; export includes all imported rows regardless of filters. Store snapshots separately and review filenames and firmware metadata before sharing.

## Preview.4 CLI integration

The Windows workflow additionally runs the published self-contained CLI against the hosted non-Lenovo VM. It checks the actual hardware observation and application version, rejects a missing reporting plan without reaching identity/LDAP/SMB, then imports both original reports and a byte-identical duplicate. The resulting dashboard must show two non-observed reports, one duplicate, no import errors and ManualReviewRequired. This exercises the native CLI boundary, not live Kerberos, physical Lenovo or manual acceptance.

## Manual pilot acceptance manifest (preview.5)

Use an independently reviewed ZIP hash for the exact tested version (not the currently running checker version). Generate a new template with pilot-acceptance-template; it starts with 15 NotTested cases. After testing on the dedicated pilot equipment, edit Outcome to Pass or Fail, set TestedUtc to the actual test time in ISO 8601 with offset, Environment to the model/OS/build or relevant server/client environment, Notes to redacted results and reproduction details, and EvidenceSha256 to one to three exact SHA-256 digests. Leave untested entries unchanged. No skip or automatic pass is supported. Record real evidence separately; do not insert secrets, recovery keys, domain identifiers or serials. Evidence can predate template creation but must not be dated in the future.

Copy each redacted evidence file to a dedicated trusted fixed-local directory, naming it UPPERCASE_SHA256.evidence (preserve the original bytes). Each file must be nonempty and at most 8 MiB. For example, obtain the digest with Get-FileHash -Algorithm SHA256 on Windows. The checker does not execute or interpret evidence files; it compares their exact bytes with the claimed hashes. The checker reads a bounded manifest and only digest-named evidence, rejects redirected/offline paths, and does not overwrite anything. The template export creates a new file only.

Run pilot-acceptance-check with the original tested version and independently reviewed ZIP SHA-256 plus the local evidence directory. A completed set of Pass claims with matching bytes yields ReadyForManualReview, never Stable approval. A failed case, untested case, missing or changed evidence remains incomplete. The JSON summary omits environment and notes, and binds the manifest bytes by SHA-256. Manually validate evidence origin, actual machine coverage and package identity; the checker does not authenticate claims or re-verify the tested application ZIP. Changing version or ZIP requires a new review, not copying acceptance status.

The graphical editor is accessible from Pilot Results → Pilot acceptance. It provides independent tested-version/ZIP pins, explicit case outcomes and timestamp entry, selected redacted local evidence copy by digest, create-only JSON saves and checks of the exact saved manifest. Edits invalidate the saved check; an external manifest change cannot be treated as a check of the displayed draft. Close/reset may ask about discarding unsaved changes. Evidence files are never automatically deleted. Native WPF smoke exercises construction/layout and editor-field conversion with synthetic data only.

## Local acceptance editor integration

Windows WPF CI exercises the actual Pilot Acceptance window, control bindings and click handlers, with only file selection and discard confirmation substituted by disposable fixture paths. It creates, edits, stages evidence, saves, reopens, detects changed bytes, preserves the previous manifest and rejects an externally changed manifest. The CLI integration checks an all-NotTested template, exact manifest digest and ManualReviewRequired. These local synthetic fixtures do not establish hardware acceptance, live domain, production deployment or real OS DPI transitions.

## Preview.5 release scope

The manual acceptance editor and CLI are included in preview.5. Build #106 validated the feature branch's native WPF local workflow and CLI after restoring the dispatcher context for the console test. The release requires its own successful main build. No physical or live-domain result is implied by these checks. All 15 new acceptance cases remain NotTested until actual tests are recorded; no evidence can automatically authorize Stable.

## Domain session and explicit selection

The GUI session can use an alternate domain account after a signed/sealed Kerberos LDAP identity check. The session is process-local and not persisted; target scope is the exact chosen DNS domain. Native domain authentication and WMI permissions require actual domain tests. Selection and opening the OU picker no longer cause directory reads; expansion and explicit commands are the only read triggers in that picker. The main window requires explicit Scan. Apply displays an advisory policy reason, while existing independent pre-write checks and confirmation remain mandatory. WPF CI opens the OU picker with a read delegate that fails if invoked during initial display, and tests the shared application icon/version. Firmware/SMB/SYSTEM authorization is unchanged.

## Local desktop embedded-choice pilot

For the exact tested desktop, capture the raw WMI row, firmware version, protection mask, eligible setting and current/desired options. Use local Scan, select the row without another WMI query, and confirm only an existing permitted Wake-on-LAN or AC recovery setting. The pilot supports no password or SVP-only with detected opcode; it binds schemas and checks the same raw row and full inventory before staging and after backup, stops on failure and requires manual restart and verification. Record actual firmware outcome and restore/verify the original value in a separate reviewed session. Do not treat simulated success as physical acceptance. Do not test on production machines until the pilot is accepted. CLI, WinPE, remote and profile authorization are unchanged.

## Preview.6 release scope

Preview.6 includes the GUI domain session, explicit read/selection behavior, shared icons, Apply explanations and local desktop embedded-choice pilot. Feature CI #112 and #114 passed, including synthetic WPF selection and simulated write sequences. Final release packaging has its own CI requirement. No physical Lenovo or live alternate-credential authentication is certified by these tests. Use the existing manual acceptance checklist with the exact tested version and independently verified release ZIP digest.

## Shared SVP session acceptance

On a dedicated test computer, set the common candidate in Settings → BIOS Password. Verify that selecting a setting never sends a password; a protected operation offers the compatible common/local candidate and an individual override. Exercise the known-correct candidate and inspect the result after the required restart. Test refusal only with an approved hardware procedure that avoids exceeding firmware password-attempt limits; verify that no automatic second invocation is made, the common candidate is suppressed for that computer and a separate individual-password dialog appears. Cancelling must leave the common candidate suppressed locally. Check that the global candidate remains separate, changing the firmware SVP invalidates the local candidate, and all candidates are cleared at process exit. Do not record actual passwords in evidence. Synthetic GUI tests verify session selection and refusal-state handling without calling BIOS methods.

## Manual remote target acceptance

Use an authorized domain computer by FQDN, short name in the selected AD domain, and IPv4/IPv6 with matching reverse/forward DNS. Verify only the explicit Read BIOS command invokes inventory. Test an address with missing or mismatched PTR/forward data: it must fail without WMI. Verify alternate-domain credential scope, actual Kerberos and reported Windows computer identity, and that changing the typed target clears any previous AD selection. Synthetic DNS/GUI tests cannot verify real DNS or live domain WMI. No direct IP authentication, workgroup support, remote firmware write or authentication downgrade is introduced.

## Automatic AD roster acceptance

Connect with an approved domain account and verify the default authenticated naming context list loads with no prefix; exercise a domain/OU with more than one LDAP page. Confirm correct partial-list disclosure at the 10,000-record cap or server/time limits. Verify the first and explicitly navigated page check at most 50 records with eight workers and skip disabled or ineligible identities. Test live Kerberos WMI success, explicit access denial, missing RPC response and missing Lenovo namespace. Confirm No response is not reported as Offline, and Online does not claim firmware-property access. Local text, OS, account and status filters do not contact computers. Disable automatic checks and use Check status, stop queued checks, and select a computer without a full BIOS read. Only Read BIOS retrieves settings/password-state. CI fixtures do not authenticate a real domain or prove endpoint reachability.

## Unified workspace pilot (preview.7)

Open the application on each supported Windows theme and representative DPI. Verify six sections, pinned local computer and embedded directory view. Opening/switching sections must not scan hardware or AD. Connect a domain session; the same Computers workspace must load the domain roster. Refresh AD with the current Windows identity. Select a local setting without a query; open its list for one firmware selection request, reselect and verify the cached list, then Scan and verify invalidation. Embedded desktop values should not require the selection API. While page status observations run, explicitly read one remote computer: queued checks stop, at most seven active observations plus one explicit read run, and the result remains in the read-only remote view. Verify it does not populate local BIOS settings or authorize Apply. Exercise retained specialized dialogs and CLI. Native synthetic tests do not certify actual BIOS access, AD or OS DPI switching.

## Dashboard and Smart Diagnostics pilot (preview.7)

Verify Dashboard tabs retain independent report folders and observations; no import simply by selecting a pane. Enable automatic refresh only explicitly, confirm the timer pauses outside the Firmware / history pane, and verify cancellation remains reachable while imports run. Exercise the Infrastructure health view and explicit Client Setup/acceptance dialogs. On authorized endpoints test Windows WMI denial, identity mismatch, missing Lenovo namespace, namespace success with Lenovo_BiosSetting denial, empty/partial settings and successful read. Verify distinct status and timestamp for the lightweight access observation and explicit BIOS read, and that no network reachability is inferred or firmware write enabled. Review diagnostic stage/HRESULT and existing raw JSON. Synthetic fixtures do not verify live endpoint ACLs, real firmware, directory access or physical display scaling.

## Guided Smart BIOS Update pilot (preview.7)

On dedicated supported Lenovo test hardware, exercise Check BIOS update and verify the exact model, installed BIOS and Windows catalog. Review the initial preflight; verify blocked observations prevent guided preparation. Multiple candidates must require selection, and candidate changes must clear both trust pins. Obtain independently trusted package and signing-certificate SHA-256 pins and an existing protected NTFS destination; check vendor release notes and applicability. Download and verify must refresh the catalog, verify pinned bytes and Windows trust, match the independent signer, and pass fresh protected-folder and installer checks. Verify changed pins or destination revoke prior approval and cancel does not execute anything. Retained downloaded files are review-only. Only after independently verifying vendor prerequisites and an explicit final confirmation may the existing installer service launch, with fresh revalidation and intent journal. Verify real completion and firmware after restart; do not retry an uncertain attempt. CI uses injected fixtures only and cannot certify actual download provenance, signer, ACLs, package compatibility or firmware flash.

## Guided application update acceptance (preview.7)

From an older preview build, explicitly open Settings / Application Updates and check preview discovery. Verify stable selection excludes prereleases; no network request before opening the update dialog. Obtain the independently reviewed ZIP SHA-256 separately; published metadata is not automatically accepted as approval. Use an existing protected fixed NTFS parent and elevation. Verify Download and prepare retains the pinned archive, exact layout and new protected version, leaving the running version untouched. Test cancellation, mismatched digest, unexpected redirects, changed release metadata and existing version collision; incomplete or modified trees must not launch. Changing channel, digest or destination invalidates approval. Decline opening the prepared version, then confirm only after reviewing it; fresh full-file verification must succeed before launch, and old GUI closes only after process creation. Exercise manual rollback with a previous independently approved archive. Do not run while a firmware operation is pending. CI fixtures do not certify actual GitHub CDN transport, protected ACL configuration, installed GUI startup or real rollback.

## Preview.8 visual and setting-help acceptance

On a ThinkCentre M70t Gen 5 and other supported families, open BIOS Settings, scan explicitly and select TXTFeature, TurboMode, SmartUSBProtection and WakeonLAN. Verify help explains the current value and only the firmware-reported choices; selecting a row must not request a BIOS read. A read-only setting and unknown option remain read-only, and the original exact choice strings and write authorization are unchanged. Open the Lenovo reference only by explicit action. Verify the same advisory help for a remote read-only result. Confirm blue selection, checkbox and progress colors with a pink Windows accent in Light, Dark and System modes, and confirm Windows contrast themes retain their system colors. Maximize and resize main and specialized windows on a real 4K/200% display; tables and help/diagnostic content must remain accessible. Test domain-scoped LDAP paging, continuation reasons, DNS failure, TCP 135 refusal and reachable RPC with blocked WMI. CI uses synthetic fixtures and cannot verify actual hardware, live AD, or physical DPI changes.
