# Changelog

## 0.1.0-preview.8

- Add offline, advisory BIOS setting and firmware-reported value descriptions, with explicit unknown-value fallback and Lenovo reference links in local and remote views.
- Replace system-dependent pink/purple accents with a muted blue/slate application palette; preserve Windows high contrast.
- Limit paged AD roster to the authenticated naming context and report exact partial-list reasons.
- Add bounded DNS and TCP 135 prechecks before automatic WMI access checks, retaining direct explicit BIOS reads.
- Enable application window resizing and maximize; adapt preflight, report and remote inventory height to available space and hide idle progress bars.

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
