# Changelog

## 0.1.0-rc.2

- Use a fixed blue-gray application palette in normal themes; preserve system high contrast.
- Prompt for independent session-only AD credentials and an existing global BIOS supervisor password at GUI startup, with independent opt-out and Skip all. A successful AD connection loads the roster.
- Show manufacturer separately from access, using confirmed WMI identity evidence, with Lenovo / Not Lenovo / Unknown / Not checked filters.
- Automatically read a single selected eligible AD computer after a short delay; optional manual mode. No automatic reads for typed targets or batch selection, and no automatic writes.
- Resize the remote BIOS workspace with a divider and Expand BIOS / Restore computers; keep Edit / Apply visible outside diagnostics, with an explicit eligibility reason.
- Add native WinPE audit and read-only USB inventory export (including Ventoy data-volume selection and explicit fallback), model and SDBM observations, unique unapproved inventory bundles and optional verified StorageWMI dependencies.
- Preserve ADK wrapper working-directory handling and verify startup files before committing and after remounting a private WIM. Distinguish WIM projections from unrelated reparse points.
- Extend Windows CI with actual DISM mount/commit/read-only remount of a disposable data WIM and new native WPF workflow checks. The previous main build passed these tests; the actual ADK WinPE image injection was explicitly NOT TESTED because the required installed add-on was unavailable. Physical Lenovo, actual WinPE/PXE/ISO boot, domain and display acceptance remain outstanding.

## 0.1.0-rc.1

- Add explicit local and remote multi-setting review and single-save execution, using fresh firmware-reported choices, overlap checks, pre-write backups and existing application write guards.
- Support remote existing-SVP Opcode and Legacy interfaces and separate per-device overrides bound to FQDN and device fingerprint. Rejected authorization does not retry a firmware write.
- Support validated embedded Optional choices on eligible ThinkCentre and ThinkStation systems without GetBiosSelections; add the documented BootUpNumLockStatus and OptionKeysDisplay values to the narrow write list.
- Add device/boot-bound remote intent journals, protected directory provisioning, fresh identity and method schema checks, and explicit pending-reboot results.
- Add fleet profile preparation with automatic authorization-mode detection, pinned local dispatch, read-only observations and a profile dashboard with search, filters, per-setting details and JSON export.
- Add protected SMB profile reporting, AD computer-account planning, server/client setup, and reporting-only SYSTEM scheduled tasks.
- Add setting/value descriptions, resizable details, and preserve lazy choice retrieval and explicit inventory reads.
- Improve application update preparation with revalidated archive reuse and side-by-side recovery. Keep the previous GUI open until the expected new main window responds; preserve prior installations and independent SHA-256 approval.
- Extend simulated, native Windows and WPF integration tests. This release candidate is not a production-approved Stable release; physical Lenovo, live AD/SMB and vendor-firmware acceptance remain outstanding.

## 0.1.0-preview.7

- Add guided application update discovery, independently pinned GitHub ZIP download, protected side-by-side staging and explicit full-file-verified version switch. Preview builds default to the preview channel. Preserve manual ZIP and rollback, existing versions and firmware-write guards.
- Consolidate local Smart BIOS Update catalog, preflight, independent trust pins, pinned package download and fresh installer review in one guided window. Preserve explicit vendor review and final confirmation, revalidation and one-attempt guard; retain manual review paths and CLI.
- Embed firmware history, pilot observations and deployment health as independent panes in one Dashboard; pause auto-refresh when hidden and preserve explicit import/acceptance and package-review gates.
- Add layered live remote WMI/identity/vendor/BIOS diagnostics with separate full-read evidence, precise stage and HRESULT advice, and no change to established JSON reports.
- Embed the AD inventory workspace in a six-section main shell with a pinned local computer and grouped credentials, reporting, infrastructure and media operations.
- Remove the separate Read choices action; load explicit choices when the list opens and cache successful results only until a new inventory.
- Prioritize single-device BIOS reads over queued page observations, reserve one of eight slots, and show structured remote settings separately from local writable state.
- Consolidate remote JSON export and collapse diagnostic details. Preserve specialized review dialogs, existing CLI, WinPE and firmware-write authorization.
- Add native WPF fixtures for the navigation, lazy choice cache and priority read workflow.

## 0.1.0-preview.6

- Automatically list AD computers using paged LDAP and local search/OS/account/access filters; bounded automatic per-page access checks with distinct denial/no-response states, cancellation and no automatic BIOS inventory.
- Accept manual remote name/FQDN/IP entry in GUI and single-target silent CLI; validate DNS identity and preserve Kerberos without implicit scans or authentication fallback.
- Add session-only global and local-device SVP selection to protected local GUI operations; prompt for an individual candidate on authorization rejection without retrying firmware.
- Add session-only alternate domain credentials for Kerberos AD and remote inventory.
- Diagnose WMI failures by namespace, stage and HRESULT; normalize single-line diagnostics.
- Add shared icons/versioned titles, explicit reads, consolidated remote inventory actions and Apply availability explanations.
- Add separate local desktop embedded-choice support with strict raw-value validation, bound WMI methods, backup and fresh inventory verification.
- Permit only the existing Wake-on-LAN/AC recovery allow-list, no-password or SVP-only opcode in the new local path; no automatic retry or reboot.
- Add simulated desktop write/failure regression tests and native WPF selection checks. Existing CLI/profile/remote/WinPE write policy unchanged. Physical and domain acceptance remains pending.

## 0.1.0-preview.5

- Add the version- and ZIP-digest-bound 15-case manual pilot acceptance manifest and local evidence verification.
- Add WPF acceptance editor with explicit case outcomes, exact tested timestamps, redacted evidence staging, create-only saves and checks of the exact saved manifest.
- Exercise native WPF controls, bindings and local click handlers with disposable fixtures; correct the console STA fixture dispatcher synchronization context.
- Add published CLI template and incomplete acceptance integration; retain all existing native and simulated firmware checks.
- Expand WPF coverage to 29 window types. Keep manual Stable approval mandatory; no firmware authorization or reboot changes.

## 0.1.0-preview.4

- Add bounded read-only hardware and domain pilot evidence commands.
- Add Pilot Results Dashboard, including model/BIOS grouping, duplicate detection, filters, import diagnostics, JSON export and explicit manual acceptance checklist.
- Exercise actual published CLI binaries with non-Lenovo inventory, rejected domain plan, duplicate evidence and dashboard import on Windows CI.
- Expand WPF smoke coverage to 28 window types, five safe native window types across three themes.
- No firmware write or reboot policy changes. Real Lenovo hardware, live domain Kerberos and server-side SMB verification still require a controlled pilot.

## 0.1.0-preview.3

- Add disposable native Windows CI coverage for SYSTEM task registration, execution, identity verification and cleanup.
- Exercise production SMB share creation and ACL helpers, encrypted loopback UNC reporting, conflict preservation and pending-report recovery.
- Verify effective local NTFS isolation and SMB access with two unprivileged test accounts; verify server-side client identity and encryption evidence.
- Keep firmware authorization and reboot behavior unchanged.
- Remaining pilot requirements: physical Lenovo firmware, live AD computer-account/Kerberos authentication, real OS DPI changes, and production-equivalent deployment. These tests do not make the preview production-approved.

## 0.1.0-preview.2

- Correct Task Scheduler missing-task HRESULT handling and Unicode XML submission.
- Preserve pending reports, validate device and job identity, and recover idempotently.
- Add stateful Lenovo BIOS, firmware and enterprise delivery simulators, native Windows regression tests and WPF smoke tests.

## 0.1.0-preview.1

- Initial published experimental preview.
